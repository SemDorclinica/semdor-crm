using Clinica.Application.Servicos;
using Clinica.Crm.Contracts;
using Clinica.Domain;
using Clinica.Domain.Entities;
using Clinica.Infrastructure;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Clinica.Crm.Bridge;

public sealed class ClinicAgendaBridge(ClinicaDbContext db,AgendaService agenda)
{
    static readonly TimeZoneInfo Zone=TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");
    static DateTime Now()=>TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow,Zone).DateTime;
    public static string Phone(string? phone)
    {
        var digits=new string((phone??"").Where(char.IsAsciiDigit).ToArray());
        if(digits.Length is 10 or 11)digits="55"+digits;
        return digits.Length is >=10 and <=15?digits:"";
    }
    public static string Revision(Agendamento a)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new{a.Id,a.PacienteId,a.DataHora,a.Status,a.ProfissionalId,a.SalaId,a.DuracaoMinutos,a.Encaixe,a.Observacoes,a.ModalidadePrevista,a.ModalidadeCodigo,a.EspecialidadeConsulta,a.EspecialidadeConsultaCodigo,a.ChegadaEm,a.InicioAtendimentoEm,a.AtendimentoId,Phone=Phone(a.Paciente?.Telefone)}))));
    public async Task<ClinicSnapshot> Snapshot(CancellationToken ct)
    {
        var now=Now();var until=now.AddDays(32);
        var catalog=await db.Especialidades.AsNoTracking().OrderBy(s=>s.Nome).Select(s=>new Specialty(s.Codigo,s.Nome,s.Ativo)).ToArrayAsync(ct);
        if(catalog.Length==0)catalog=Enum.GetValues<Especialidade>().Select(e=>new Specialty(e.ToString(),EspecialidadeInfo.NomeExibicao(e))).ToArray();
        var appointments=await db.Agendamentos.AsNoTracking().Include(a=>a.Paciente).Include(a=>a.Profissional).Where(a=>a.DataHora>=now.AddDays(-1)&&a.DataHora<until).OrderBy(a=>a.DataHora).Take(5000).ToListAsync(ct);
        var ids=appointments.Select(a=>a.Id).ToArray();
        var contacts=await db.Contatos.AsNoTracking().Where(c=>c.Tipo==TipoContato.ConfirmacaoSessao&&c.AgendamentoId!=null&&ids.Contains(c.AgendamentoId.Value)).ToListAsync(ct);
        return new(DateTimeOffset.UtcNow,catalog,appointments.Select(a=>{
            var code=a.EspecialidadeConsultaCodigo??a.EspecialidadeConsulta?.ToString()??"";
            var contact=contacts.FirstOrDefault(c=>c.AgendamentoId==a.Id);
            var confirmation=contact?.Status==StatusContato.Respondido?"responded":contact?.Status==StatusContato.Enviado?"notified":contact?.Status==StatusContato.Dispensado?"dismissed":"pending";
            return new ClinicAppointment(a.Id,a.PacienteId,a.Paciente?.Nome??"Paciente",Phone(a.Paciente?.Telefone),new DateTimeOffset(DateTime.SpecifyKind(a.DataHora,DateTimeKind.Unspecified),Zone.GetUtcOffset(a.DataHora)),code,catalog.FirstOrDefault(s=>s.Code==code)?.Name??code,a.Profissional?.Nome??"",a.Status==StatusAgendamento.Agendado?"scheduled":a.Status.ToString(),Revision(a),confirmation);
        }).ToArray());
    }
    public async Task<ClinicDecisionResult> Decide(ClinicDecision input,CancellationToken ct)
    {
        if(!Guid.TryParseExact(input.CommandId,"N",out _)||input.AppointmentId<=0||input.Decision is not("confirm" or "cancel" or "notified")||string.IsNullOrWhiteSpace(input.MessageId)||input.MessageId.Length>300||input.Phone is null||input.Phone.Length is <10 or >15||input.Revision is null||input.Revision.Length!=64)
            throw new InvalidOperationException("Comando inválido.");
        var prefix="CRM:"+input.CommandId+":";
        var hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(input))));
        var marker=prefix+hash;
        await using var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable,ct);
        var prior=await db.Auditoria.AsNoTracking().FirstOrDefaultAsync(a=>(a.Acao=="CrmConfirmacao"||a.Acao=="CrmCancelamento"||a.Acao=="CrmLembrete")&&a.Detalhe!=null&&a.Detalhe.StartsWith(prefix),ct);
        if(prior is not null){if(prior.Detalhe!=marker)throw new InvalidOperationException("Comando já utilizado.");return Result(input.Decision);}
        var ap=await db.Agendamentos.Include(a=>a.Paciente).SingleOrDefaultAsync(a=>a.Id==input.AppointmentId,ct)??throw new InvalidOperationException("Horário não encontrado.");
        if(ap.Status!=StatusAgendamento.Agendado||ap.DataHora<=Now()||ap.ChegadaEm is not null||ap.InicioAtendimentoEm is not null||ap.AtendimentoId is not null||Revision(ap)!=input.Revision||Phone(ap.Paciente?.Telefone)!=input.Phone)
            throw new InvalidOperationException("Horário ou contato alterado.");
        var contact=await db.Contatos.SingleOrDefaultAsync(c=>c.Tipo==TipoContato.ConfirmacaoSessao&&c.AgendamentoId==ap.Id,ct);
        if(contact is null){contact=new(){PacienteId=ap.PacienteId,AgendamentoId=ap.Id,Tipo=TipoContato.ConfirmacaoSessao,Origem=ContatoCampanha.OrigemDeAgendamento(ap.Id),Referencia=DateOnly.FromDateTime(ap.DataHora)};db.Contatos.Add(contact);}
        if(input.Decision=="notified")
        {
            if(contact.Status==StatusContato.Pendente)contact.Status=StatusContato.Enviado;
            contact.EnviadoEm??=Now();contact.EnviadoPor="CRM · WhatsApp";contact.Canal=CanalContato.WhatsApp;
            db.Auditoria.Add(new(){Acao="CrmLembrete",Operador="CRM · WhatsApp",PacienteId=ap.PacienteId,Detalhe=marker,DataHora=Now()});
            await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);return Result(input.Decision);
        }
        contact.Status=StatusContato.Respondido;contact.RespondidoEm=Now();contact.EnviadoEm??=Now();contact.Canal=CanalContato.WhatsApp;
        contact.Comentario=input.Decision=="confirm"?"Paciente confirmou intenção de comparecer pelo WhatsApp. Não representa presença ou atendimento realizado.":"Paciente solicitou cancelamento deste horário pelo WhatsApp.";
        db.Auditoria.Add(new(){Acao=input.Decision=="confirm"?"CrmConfirmacao":"CrmCancelamento",Operador="CRM · resposta do paciente",PacienteId=ap.PacienteId,Detalhe=marker,DataHora=Now()});
        // Reuse the clinic's cancellation logic: this also handles related billing guides.
        // Confirmation deliberately does not call ConfirmarPresencaAsync.
        if(input.Decision=="cancel")await agenda.CancelarAsync(ap.Id,"CRM · cancelamento solicitado pelo paciente",ct);
        else await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);return Result(input.Decision);
    }
    static ClinicDecisionResult Result(string decision)=>decision=="notified"?new("notified","Lembrete registrado na clínica"):decision=="confirm"?new("confirmed","Intenção de comparecer registrada na clínica"):new("cancelled","Agendamento cancelado na clínica a pedido do paciente");
}
