using Clinica.Crm.Bridge;
using Clinica.Crm.Contracts;
using Clinica.Domain;
using Clinica.Domain.Entities;
using Clinica.Infrastructure;
using Clinica.Application.Servicos;
using Microsoft.EntityFrameworkCore;
using Npgsql;

// Creates and drops only its own randomly named database. Never accepts a production connection.
if(!OperatingSystem.IsLinux()||Environment.UserName!="postgres")throw new InvalidOperationException("Execute como postgres no servidor de homologação.");
var database="crm_recall_test_"+Guid.NewGuid().ToString("N");
await using var admin=new NpgsqlConnection("Host=/var/run/postgresql;Port=45432;Database=postgres;Username=postgres;Pooling=false");
await admin.OpenAsync();
await new NpgsqlCommand($"CREATE DATABASE {database}",admin).ExecuteNonQueryAsync();
try {
    await using var db=new ClinicaDbContext(new DbContextOptionsBuilder<ClinicaDbContext>().UseNpgsql($"Host=/var/run/postgresql;Port=45432;Database={database};Username=postgres;Pooling=false").Options);
    await db.Database.EnsureCreatedAsync();
    var today=DateOnly.FromDateTime(DateTime.Today);var now=DateTime.SpecifyKind(DateTime.Now,DateTimeKind.Unspecified);
    var p=new Paciente{Nome="VALIDACAO FICTICIA CRM",Telefone="11999990001"};db.Pacientes.Add(p);
    db.Consentimentos.Add(new(){Paciente=p,Finalidade=FinalidadeConsentimento.ComunicacaoEMarketing,Concedido=true,RegistradoEm=now});
    db.Atendimentos.AddRange(new(){Paciente=p,Modalidade=ModalidadeAtendimento.BsvComAcupuntura,Data=today.AddDays(-90),RealizadoEm=now.AddDays(-90)},new(){Paciente=p,Modalidade=ModalidadeAtendimento.Consulta,Data=today.AddDays(-2),RealizadoEm=now.AddDays(-2)});
    var recall=new AcompanhamentoPaciente{Paciente=p,Tipo=TipoAcompanhamento.Recall,Modalidade=ModalidadeAtendimento.BsvComAcupuntura,ReferenciaEm=now.Date.AddDays(-90),CriadoEm=now,ProximoContato=today};db.Acompanhamentos.Add(recall);await db.SaveChangesAsync();
    var bridge=new ClinicRecallBridge(db);var snapshot=await bridge.Snapshot(default);
    if(snapshot.Candidates.Single(c=>c.Kind=="bsv").Days!=90||snapshot.Candidates.Single(c=>c.Kind=="return").Days!=2)throw new Exception("Contagem por modalidade incorreta.");
    var notice=new RecallNotice(Guid.NewGuid().ToString("N"),p.Id,recall.Id,"validation-fake-message",DateTimeOffset.UtcNow);
    await bridge.Notice(notice,default);await bridge.Notice(notice,default);
    if(await db.Contatos.CountAsync()!=1||await db.ContatosAcompanhamento.CountAsync()!=1)throw new Exception("Histórico duplicado.");
    var ap=new Agendamento{Paciente=p,DataHora=now.AddDays(2),ModalidadePrevista=ModalidadeAtendimento.BsvComAcupuntura};db.Agendamentos.Add(ap);await db.SaveChangesAsync();
    if((await bridge.Snapshot(default)).Candidates.Single(c=>c.Kind=="bsv").BlockReason!="Retorno já agendado")throw new Exception("Agendamento futuro não bloqueou recall.");
    var repo=new ClinicaRepositorio(db);var agenda=new ClinicAgendaBridge(db,new AgendaService(repo,new AtendimentoService(repo)));
    var confirm=new ClinicDecision(Guid.NewGuid().ToString("N"),ap.Id,ClinicAgendaBridge.Revision(ap),ClinicAgendaBridge.Phone(p.Telefone),"confirm","fictitious-confirm");
    await agenda.Decide(confirm,default);await agenda.Decide(confirm,default);
    if(ap.Status!=StatusAgendamento.Agendado||ap.AtendimentoId!=null||ap.ChegadaEm!=null)throw new Exception("Confirmação alterou presença.");
    var cancel=confirm with{CommandId=Guid.NewGuid().ToString("N"),Decision="cancel",MessageId="fictitious-cancel"};
    await agenda.Decide(cancel,default);await agenda.Decide(cancel,default);
    if(ap.Status!=StatusAgendamento.Cancelado)throw new Exception("Cancelamento não aplicado.");
    Console.WriteLine("PostgreSQL isolado: recall, modalidades, histórico idempotente, agenda futura, confirmação e cancelamento aprovados.");
} finally {
    NpgsqlConnection.ClearAllPools();await new NpgsqlCommand($"DROP DATABASE {database} WITH (FORCE)",admin).ExecuteNonQueryAsync();
}
