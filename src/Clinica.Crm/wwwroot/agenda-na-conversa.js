'use strict';
// A AGENDA DENTRO DA CONVERSA (26/11/2026, pedido do dono, proposta aprovada do Design SemDor:
// Shared/Clinica/crm-ux/proposta/agenda-na-conversa/). A secretária marca, remarca, desmarca e confere vagas SEM sair da
// conversa: a aba "Agenda" do painel do contato. Nenhuma regra de agenda mora aqui — tudo passa pelas rotas da conversa
// que já falam com a ponte do Clinica:
//   horários da paciente  GET  conversations/{id}/clinic-context        (a agenda da clínica, com a ficha conferida)
//   vagas                 POST conversations/{id}/booking/slots         (BuscaDeVagas do Clinica, por profissional)
//   marcar                POST .../booking/hold  →  .../booking/confirm (AgendaService.AgendarAsync)
//   remarcar              POST .../scheduling/slots → .../scheduling/reschedule
//   desmarcar             POST .../scheduling/cancel                    (CancelarAsync: suspende as guias)
// Nada sai sozinho: depois de cada ação a mensagem pronta vai para o campo da conversa, para a secretária revisar e enviar.
(function (raiz) {
  const FUSO = 'America/Sao_Paulo';
  const SEMANA = ['dom', 'seg', 'ter', 'qua', 'qui', 'sex', 'sáb'];

  // ---- datas no horário de Brasília (a agenda é da clínica, não do navegador) ----
  const diaDe = iso => new Date(iso).toLocaleDateString('en-CA', { timeZone: FUSO });            // "2026-11-27"
  const horaDe = iso => new Date(iso).toLocaleTimeString('pt-BR', { timeZone: FUSO, hour: '2-digit', minute: '2-digit' });
  const ddmm = dia => dia.slice(8, 10) + '/' + dia.slice(5, 7);
  const semanaDe = dia => SEMANA[new Date(dia + 'T12:00:00Z').getUTCDay()];
  /** "hoje", "amanhã" ou "sex 27/11" — o rótulo da proposta. */
  function rotuloDoDia(dia, hoje) {
    if (dia === hoje) return 'hoje';
    const amanha = new Date(hoje + 'T12:00:00Z'); amanha.setUTCDate(amanha.getUTCDate() + 1);
    if (dia === amanha.toISOString().slice(0, 10)) return 'amanhã';
    return semanaDe(dia) + ' ' + ddmm(dia);
  }
  /** "14h", "8h30" — como se fala na mensagem. */
  function horaFalada(iso) { const [h, m] = horaDe(iso).split(':'); return Number(h) + 'h' + (m === '00' ? '' : m); }
  /** "Dra. Helena Duarte" → "Dra. Helena"; sem título, o primeiro nome e o sobrenome. */
  function profissionalCurto(nome) {
    const n = String(nome || '').trim().split(/\s+/);
    return /^dra?\.?$/i.test(n[0] || '') ? n.slice(0, 2).join(' ') : n.slice(0, 2).join(' ');
  }
  /** "com a Dra. Helena", "com o Dr. Túlio", "com Helena Duarte" (sem título, sem artigo). */
  function comQuem(nome) {
    const curto = profissionalCurto(nome);
    return /^dra\b/i.test(curto) ? 'com a ' + curto : /^dr\b/i.test(curto) ? 'com o ' + curto : curto ? 'com ' + curto : '';
  }
  const primeiroNome = nome => String(nome || '').trim().split(/\s+/)[0] || '';
  const juntar = lista => lista.length <= 1 ? lista.join('') : lista.slice(0, -1).join(', ') + ' ou ' + lista[lista.length - 1];

  // ---- AS MENSAGENS PRONTAS: cópia LITERAL das do Clinica (RascunhosDaConversa.Marcacao/Remarcacao/Cancelamento e
  // AgendaDaConversa.HorariosLivres, PR #408), as mesmas dos apps Recepção e Gerente — "o mesmo fato tem a mesma palavra
  // nas duas pontas". Mudou lá, muda aqui: tests/agenda-na-conversa.test.cjs compara com os exemplos do Clinica.
  const SEMANA_LONGA = ['domingo', 'segunda-feira', 'terça-feira', 'quarta-feira', 'quinta-feira', 'sexta-feira', 'sábado'];
  /** MensagensDeContato.QuandoPorExtenso: "hoje às 14:00", "amanhã às 09:00", "sexta-feira, 27/11 às 10:00". */
  function quandoPorExtenso(iso, hoje) {
    const dia = diaDe(iso), amanha = new Date(hoje + 'T12:00:00Z'); amanha.setUTCDate(amanha.getUTCDate() + 1);
    const texto = dia === hoje ? 'hoje' : dia === amanha.toISOString().slice(0, 10) ? 'amanhã'
      : `${SEMANA_LONGA[new Date(dia + 'T12:00:00Z').getUTCDay()]}, ${ddmm(dia)}`;
    return `${texto} às ${horaDe(iso)}`;
  }
  /** ConversasNaTela.PrimeiroNomeOu(nome, ""): o primeiro nome, ou vazio quando não há letra. */
  const quemFala = nome => /\p{L}/u.test(String(nome || '')) ? String(nome).trim().split(/\s+/)[0] : '';
  /** RascunhosDaConversa.ComQuem: " com a Dra. Helena", " com o Dr. Marcos", " com Fulano"; vazio sem profissional. */
  function comQuemNaFrase(profissional) {
    const p = String(profissional || '').trim();
    if (!p) return '';
    return /^dra\./i.test(p) ? ` com a ${p}` : /^dr\./i.test(p) ? ` com o ${p}` : ` com ${p}`;
  }
  /** ModeloDoWhatsApp.NaFrase, pelo nome do atendimento que a agenda dá: "sessão de BSV", "acupuntura" ou "consulta". */
  function naFrase(atendimento) {
    const a = String(atendimento || '').toLowerCase(), bsv = /\bbsv\b/.test(a), acup = a.includes('acupuntura');
    return bsv && acup ? 'sessão de BSV e acupuntura' : bsv ? 'sessão de BSV' : acup ? 'acupuntura' : 'consulta';
  }
  const QUALQUER_COISA = 'Qualquer coisa é só chamar.';
  /** RascunhosDaConversa.NaFraseDoRotulo (#414): "Acupuntura (apenas)" vira "acupuntura"; sem rótulo, "o atendimento". */
  const naFraseDoRotulo = atendimento => String(atendimento || '').replace(/\s*\([^)]*\)/g, '').trim().toLowerCase() || 'o atendimento';
  // Reserva sem ficha (nov/2026): os convênios atendidos, os motivos (ReservaDeHorario.MotivosDeDesmarcar) e o limite
  // (ReservaDeHorarioRegras.LimiteAbertasPorTelefone) — quem recusa é o servidor; aqui só se avisa antes.
  const CONVENIOS = ['Unimed', 'SulAmérica', 'Saúde Petrobras', 'Amil'];
  const MOTIVOS_DA_RESERVA = ['A pessoa pediu', 'Não respondeu', 'A clínica precisou'];
  const LIMITE_DE_RESERVAS = 2;
  const Mensagens = {
    // A reserva sem ficha (Clinica #414, RascunhosDaConversa.Reserva / RemarcacaoDaReserva / CancelamentoDaReserva), palavra por palavra.
    reserva: ({ nome, servico, inicio, profissional, convenio }, hoje) => {
      const quem = quemFala(nome), carteirinha = String(convenio || '').trim() ? `, e traga a carteirinha da ${String(convenio).trim()}` : '';
      return `Pronto${quem ? ', ' + quem : ''}! Reservei ${naFraseDoRotulo(servico)} para ${quandoPorExtenso(inicio, hoje)}${comQuemNaFrase(profissional)}. `
        + `No dia, chegue 10 minutos antes para fazermos o seu cadastro${carteirinha}. ${QUALQUER_COISA}`;
    },
    reservaRemarcada: ({ nome, servico, antes, inicio, profissional }, hoje) => {
      const quem = quemFala(nome);
      return `Pronto${quem ? ', ' + quem : ''}! A sua reserva de ${naFraseDoRotulo(servico)} passou de ${quandoPorExtenso(antes, hoje)} para ${quandoPorExtenso(inicio, hoje)}${comQuemNaFrase(profissional)}. ${QUALQUER_COISA}`;
    },
    reservaCancelada: ({ nome, inicio }, hoje) => {
      const quem = quemFala(nome);
      return `${quem ? quem + ', c' : 'Olá! C'}ancelei a sua reserva de ${quandoPorExtenso(inicio, hoje)}. Quando quiser outro horário, é só me chamar por aqui.`;
    },
    marcado: ({ paciente, servico, inicio, profissional }, hoje) => {
      const quem = quemFala(paciente);
      return `Pronto${quem ? ', ' + quem : ''}! Marquei a sua ${naFrase(servico)} para ${quandoPorExtenso(inicio, hoje)}${comQuemNaFrase(profissional)}. ${QUALQUER_COISA}`;
    },
    remarcado: ({ paciente, servico, antes, inicio, profissional }, hoje) => {
      const quem = quemFala(paciente);
      return `Pronto${quem ? ', ' + quem : ''}! A sua ${naFrase(servico)} passou de ${quandoPorExtenso(antes, hoje)} para ${quandoPorExtenso(inicio, hoje)}${comQuemNaFrase(profissional)}. ${QUALQUER_COISA}`;
    },
    desmarcado: ({ paciente, inicio, profissional }, hoje) => {
      const quem = quemFala(paciente);
      return `${quem ? quem + ', d' : 'Olá! D'}esmarquei o seu horário de ${quandoPorExtenso(inicio, hoje)}${comQuemNaFrase(profissional)}. Quando quiser remarcar, é só me chamar por aqui.`;
    },
    /** AgendaDaConversa.HorariosLivres: as 3 primeiras (o mesmo horário de dois profissionais é UMA opção). */
    horarios: ({ paciente, servico, profissional, vagas }, hoje) => {
      if (!vagas.length) return null;
      const quem = quemFala(paciente), fixo = !!profissional;
      const atendimento = String(servico || '').replace(/\s*\([^)]*\)/g, '').trim().toLowerCase();
      const vistas = new Set(), proximas = [];
      for (const v of [...vagas].sort((a, b) => new Date(a.inicio) - new Date(b.inicio))) {
        const k = new Date(v.inicio).getTime(); if (vistas.has(k)) continue; vistas.add(k); proximas.push(v); if (proximas.length === 3) break;
      }
      const itens = proximas.map(v => quandoPorExtenso(v.inicio, hoje) + (fixo ? '' : ` (${v.profissional})`));
      return `${quem ? quem + ', t' : 'Olá! T'}enho estes horários de ${atendimento}${fixo ? comQuemNaFrase(profissional) : ''}: ${juntar(itens)}. Qual fica melhor?`;
    }
  };

  // ---- o que a tela oferece (puro, com teste) ----
  /**
   * "Especialidade" da proposta = o atendimento da agenda: o serviço que não pede especialidade (Acupuntura, BSV…) e,
   * para o que pede, cada especialidade. TODAS aparecem (decisão do dono), desde que alguém atenda.
   */
  function opcoesDeAtendimento(catalogo) {
    const pedem = catalogo.services.filter(s => s.requiresSpecialty);
    const opcoes = [];
    for (const s of catalogo.services) {
      if (!s.requiresSpecialty) opcoes.push({ chave: 's:' + s.code, rotulo: s.name, servico: s.code, especialidade: null });
      else for (const e of catalogo.specialties)
        opcoes.push({ chave: 'e:' + s.code + ':' + e.code, rotulo: pedem.length > 1 ? e.name + ' · ' + s.name : e.name, servico: s.code, especialidade: e.code });
    }
    return opcoes.filter(o => profissionaisDe(catalogo, o).length > 0);
  }
  /** Quem atende este atendimento (a mesma conferência das qualificações do painel antigo). */
  function profissionaisDe(catalogo, opcao) {
    return catalogo.professionals.filter(p =>
      (!p.qualifications || p.qualifications.some(q => q.serviceCode === opcao.servico && (q.specialtyCode || null) === (opcao.especialidade || null)))
      && (p.specialtyCode !== 'Psicologia' || opcao.especialidade === 'Psicologia'));
  }
  /** As vagas de vários profissionais numa lista só, em ordem de hora; no empate, pela ordem dos profissionais. */
  function juntarVagas(porProfissional) {
    return porProfissional.flatMap(({ profissional, ofertaId, inicios }) => inicios.map(inicio => ({ inicio, profissional: profissional.name, profissionalId: profissional.id, ofertaId })))
      .sort((a, b) => new Date(a.inicio) - new Date(b.inicio));
  }
  const porDia = vagas => vagas.reduce((m, v) => { const d = diaDe(v.inicio); (m[d] ||= []).push(v); return m; }, {});

  // ---- O CALENDÁRIO DO MÊS INTEIRO (26/11/2026, pedido do dono; o mesmo dos apps, Clinica #408) ----
  /** AgendaDaConversa.GradeDoMes: SEMPRE 6 semanas × 7 dias, de domingo a sábado, com as pontas dos meses vizinhos. */
  function gradeDoMes(mes) {
    const [y, m] = mes.split('-').map(Number), d1 = new Date(Date.UTC(y, m - 1, 1));
    const inicio = new Date(d1); inicio.setUTCDate(1 - d1.getUTCDay());
    return Array.from({ length: 42 }, (_, i) => { const d = new Date(inicio); d.setUTCDate(inicio.getUTCDate() + i); return d.toISOString().slice(0, 10); });
  }
  /** AgendaDaConversa.MesesParaEscolher: o mês atual e os 6 seguintes (o dia 1 de cada um). */
  const MESES_A_FRENTE = 6;
  function mesesParaEscolher(hoje) {
    const [y, m] = hoje.split('-').map(Number);
    return Array.from({ length: MESES_A_FRENTE + 1 }, (_, i) => new Date(Date.UTC(y, m - 1 + i, 1)).toISOString().slice(0, 10));
  }
  const MESES = ['Janeiro', 'Fevereiro', 'Março', 'Abril', 'Maio', 'Junho', 'Julho', 'Agosto', 'Setembro', 'Outubro', 'Novembro', 'Dezembro'];
  /** "Novembro 2026". */
  const nomeDoMes = mes => MESES[Number(mes.slice(5, 7)) - 1] + ' ' + mes.slice(0, 4);
  /** O último dia do mês ("2026-11-30"). */
  const fimDoMes = mes => { const [y, m] = mes.split('-').map(Number); return new Date(Date.UTC(y, m, 0)).toISOString().slice(0, 10); };
  /** "sexta-feira, 27/11" — o título dos horários do dia (o dddd, dd/MM dos apps). */
  const tituloDoDia = dia => `${SEMANA_LONGA[new Date(dia + 'T12:00:00Z').getUTCDay()]}, ${ddmm(dia)}`;
  /**
   * AgendaDaConversa.DoDia: as vagas de um dia, pela hora. Com "qualquer um" (umPorHorario), um botão por HORÁRIO — o
   * primeiro profissional livre nele: cinco profissionais às 14:00 são uma opção para a paciente, não cinco botões.
   */
  function doDia(vagas, dia, umPorHorario) {
    const lista = vagas.filter(v => diaDe(v.inicio) === dia).sort((a, b) => new Date(a.inicio) - new Date(b.inicio));
    if (!umPorHorario) return lista;
    const vistas = new Set();
    return lista.filter(v => { const k = new Date(v.inicio).getTime(); if (vistas.has(k)) return false; vistas.add(k); return true; });
  }
  const escHtml = t => String(t ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[c]);
  const SVG = { ant: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M15 6l-6 6 6 6"/></svg>', prox: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M9 6l6 6-6 6"/></svg>',
    abaixo: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M6 9l6 6 6-6"/></svg>' };
  /**
   * O calendário (HTML puro, o mesmo que o teste de corte mede): "‹ Novembro 2026 ⌄ › Hoje", os dias da semana alinhados
   * e a grade de 6 × 7 em células iguais — o número num círculo e o ponto verde na linha de baixo. Dia de fora do mês é
   * claro, passado é apagado, só dia com vaga é tocável; o escolhido é cheio e o de hoje tem contorno.
   */
  function htmlCalendario({ mes, hoje, diasComVaga, dia, carregando }) {
    const meses = mesesParaEscolher(hoje), primeiro = meses[0], ultimo = meses[meses.length - 1];
    let g = ['D', 'S', 'T', 'Q', 'Q', 'S', 'S'].map(x => `<span class="ag-sem" aria-hidden="true">${x}</span>`).join('');
    for (const d of gradeDoMes(mes)) {
      const doMes = d.slice(0, 7) === mes.slice(0, 7), tem = doMes && d >= hoje && !carregando && diasComVaga.has(d);
      const cls = ['ag-dia', doMes ? '' : 'ag-fora', d < hoje ? 'ag-passado' : '', tem ? 'ag-tem' : '', d === hoje ? 'ag-hoje' : '', d === dia ? 'ag-sel' : ''].filter(Boolean).join(' ');
      g += `<button type="button" class="${cls}" ${tem ? `data-ag="dia" data-dia="${d}"` : 'disabled'} aria-pressed="${d === dia}" aria-label="${escHtml(tituloDoDia(d))}${tem ? ', tem vaga' : ', sem vaga'}"><span class="ag-num">${Number(d.slice(8, 10))}</span><span class="ag-ponto" aria-hidden="true"></span></button>`;
    }
    return `<div class="ag-cal${carregando ? ' ag-carregando' : ''}" aria-busy="${!!carregando}"><div class="ag-cal-topo">`
      + `<button type="button" class="ag-icone" aria-label="Mês anterior" data-ag="mes" data-k="-1" ${mes <= primeiro ? 'disabled' : ''}>${SVG.ant}</button>`
      + `<label class="ag-mes"><select data-ag-campo="mes" aria-label="Escolher o mês">${meses.map(m => `<option value="${m}" ${m === mes ? 'selected' : ''}>${nomeDoMes(m)}</option>`).join('')}</select>${SVG.abaixo}</label>`
      + `<button type="button" class="ag-icone" aria-label="Próximo mês" data-ag="mes" data-k="1" ${mes >= ultimo ? 'disabled' : ''}>${SVG.prox}</button>`
      + `<button type="button" class="ag-btn ag-txt ag-mini ag-hoje-btn" data-ag="mes-hoje" ${mes === primeiro ? 'disabled' : ''}>Hoje</button>`
      + `</div><div class="ag-grade">${g}</div></div>`;
  }
  /** Os horários do dia escolhido (HTML puro): com "qualquer um", o nome de quem atende embaixo da hora. */
  function htmlSlots({ dia, vagas, profissionalFixo }) {
    return `<section class="ag-sec ag-do-dia"><h3>${escHtml(tituloDoDia(dia))} · ${vagas.length} ${vagas.length === 1 ? 'vaga' : 'vagas'}</h3>` + (vagas.length
      ? '<div class="ag-slots">' + vagas.map((v, i) => `<button type="button" class="ag-slot" data-ag="escolher-dia" data-i="${i}"${profissionalFixo ? '' : ` title="${escHtml(horaDe(v.inicio) + ' · ' + v.profissional)}"`}>${horaDe(v.inicio)}${profissionalFixo ? '' : `<small>${escHtml(profissionalCurto(v.profissional))}</small>`}</button>`).join('') + '</div>'
      : '<p class="ag-vazio">Sem vaga neste dia.</p>') + '</section>';
  }
  /** Especialidade, profissional e a linha do convênio (HTML puro). */
  function htmlFiltros({ opcoes, opcaoChave, profissionais, profissionalId, convenio, rotulo, duracao }) {
    return `<div class="ag-filtros"><label>Especialidade<select data-ag-campo="opcao">${opcoes.map(o => `<option value="${escHtml(o.chave)}" ${o.chave === opcaoChave ? 'selected' : ''}>${escHtml(o.rotulo)}</option>`).join('')}</select></label>`
      + `<label>Profissional<select data-ag-campo="profissional"><option value="">Qualquer um</option>${profissionais.map(p => `<option value="${p.id}" ${String(p.id) === String(profissionalId) ? 'selected' : ''}>${escHtml(p.name)}</option>`).join('')}</select></label>`
      + `<div class="ag-info">${convenio ? `<span class="ag-selo ag-neu">${escHtml(convenio)}</span>` : ''}<span>${escHtml(rotulo || '')}${duracao ? ' · ' + duracao + ' min' : ''} · regras do convênio aplicadas pela agenda da clínica</span></div></div>`;
  }


  // ---- A RESERVA SEM FICHA (nov/2026; proposta aprovada do Design SemDor): o HTML puro, com teste de corte ----
  const ICONE_VOLTA = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M15 6l-6 6 6 6"/></svg>';
  const ICONE_SETA = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M5 12h14M13 6l6 6-6 6"/></svg>';
  const recusa = aviso => aviso ? `<div class="ag-aviso ag-er" role="alert"><b>A agenda recusou</b><span>${escHtml(aviso)}</span></div>` : '';
  /**
   * A resposta ao lembrete da véspera com as MESMAS palavras da agenda dos apps (ReservasNaAgendaDoDia.Resposta, Clinica #416):
   * [texto, tom] ou null quando o lembrete não saiu. O código vem da ponte (ClinicReservation.Reminder).
   */
  function respostaDoLembrete(codigo) {
    return ({ confirmed: ['Confirmou', 'ag-ok'], 'cancel-requested': ['Pediu para cancelar', 'ag-er'], 'reschedule-requested': ['Não vem — remarcar', 'ag-av'],
      sent: ['Não confirmou', 'ag-neu'] })[codigo] || null;
  }
  /** O rodapé preso embaixo do painel nas telas de decisão: o botão principal sempre ao alcance. */
  function htmlRodapeReservar({ remarcando, enviando }) {
    return `<button type="button" class="ag-btn" data-ag="voltar">Voltar</button><button type="button" class="ag-btn ag-pri" data-ag="reservar" ${enviando ? 'disabled' : ''}>${enviando ? 'Gravando…' : remarcando ? 'Remarcar' : 'Reservar'}</button>`;
  }
  function htmlRodapeDesmarcarReserva({ motivo, enviando }) {
    return `<button type="button" class="ag-btn" data-ag="voltar">Voltar</button><button type="button" class="ag-btn ag-perigo ag-cheio" data-ag="desmarcar-reserva" ${!motivo || enviando ? 'disabled' : ''}>${enviando ? 'Desmarcando…' : 'Desmarcar'}</button>`;
  }
  /** As reservas abertas deste telefone: [{ id, quando, linha, lembrete }]. Virar paciente é no balcão (a ponte não cria ficha). */
  function htmlReservas({ reservas, podeMexer }) {
    if (!reservas.length) return '';
    return `<section class="ag-sec"><h3>${reservas.length === 1 ? 'Reserva' : 'Reservas'}</h3><div class="ag-lista">` + reservas.map(r =>
      `<div class="ag-reserva"><div class="ag-linha"><div><b>Reserva · ${escHtml(r.quando)}</b><small>${escHtml(r.linha)}</small></div><span class="ag-selos"><span class="ag-selo ag-res">sem ficha</span>${(t => t ? `<span class="ag-selo ${t[1]}">${t[0]}</span>` : '')(respostaDoLembrete(r.lembrete))}</span></div>`
      + (podeMexer ? `<div class="ag-acoes"><button type="button" class="ag-btn ag-mini" data-ag="remarcar-reserva" data-id="${r.id}">Remarcar</button><button type="button" class="ag-btn ag-mini ag-perigo" data-ag="pedir-desmarcar-reserva" data-id="${r.id}">Desmarcar</button></div>` : '')
      + '<small>Virar paciente: no balcão, na agenda da clínica.</small></div>').join('') + '</div></section>'
      + (reservas.length >= LIMITE_DE_RESERVAS ? `<div class="ag-aviso" role="status"><b>Este telefone já tem ${reservas.length} reservas abertas</b><span>Desmarque uma ou faça o cadastro no balcão ("Virar paciente") para reservar outro horário.</span></div>` : '');
  }
  /** O resumo da reserva: o nome (do WhatsApp, corrigível) e particular ou convênio. Nada de CPF nem carteirinha. */
  function htmlReservar({ quando, de, profissional, oque, nome, via, convenio, aviso }) {
    let h = `<button type="button" class="ag-btn ag-txt ag-mini ag-voltar" data-ag="voltar">${ICONE_VOLTA} Voltar aos horários</button>
      <section class="ag-sec"><h3>${de ? 'Remarcar a reserva' : 'Reservar o horário'}</h3><div class="ag-cartao ag-resumo"><dl>
      <dt>Quando</dt><dd>${de ? `<span class="ag-de-para"><s>${escHtml(de)}</s>${ICONE_SETA}${escHtml(quando)}</span>` : escHtml(quando)}</dd>
      <dt>Com</dt><dd>${escHtml(profissional)}</dd><dt>O quê</dt><dd>${escHtml(oque)}</dd></dl></div></section>`;
    if (!de) h += `<section class="ag-sec ag-form"><label class="ag-campo">Nome<input data-ag-campo="nome" maxlength="120" autocomplete="off" value="${escHtml(nome)}"><small>Como a pessoa se apresentou no WhatsApp. Dá para corrigir.</small></label>
      <div class="ag-campo"><span>Atendimento</span><div class="ag-seg" role="group" aria-label="Atendimento">${['Particular', 'Convênio'].map(v => `<button type="button" data-ag="via" data-via="${v}" aria-pressed="${via === v}">${v}</button>`).join('')}</div></div>
      ${via !== 'Particular' ? `<label class="ag-campo">Qual convênio<select data-ag-campo="convenio">${CONVENIOS.map(v => `<option ${v === convenio ? 'selected' : ''}>${escHtml(v)}</option>`).join('')}</select><small>Sem carteirinha agora: ela traz no dia.</small></label>` : ''}
      <div class="ag-aviso ag-info" role="note"><span>É uma reserva, não um cadastro. Ficam só o nome e este telefone, e o horário fica ocupado na agenda. No balcão, Virar paciente completa a ficha.</span></div></section>`;
    return h + recusa(aviso);
  }
  /** Desmarcar a reserva: um dos três motivos (ReservaDeHorario.MotivosDeDesmarcar). */
  function htmlDesmarcarReserva({ quando, linha, motivo, aviso }) {
    return `<button type="button" class="ag-btn ag-txt ag-mini ag-voltar" data-ag="voltar">${ICONE_VOLTA} Voltar</button>
      <section class="ag-sec"><h3>Desmarcar a reserva</h3><div class="ag-cartao"><b>${escHtml(quando)}</b><div class="ag-mudo">${escHtml(linha)}</div></div></section>
      <section class="ag-sec"><h3>Motivo</h3><div class="ag-motivos">${MOTIVOS_DA_RESERVA.map(m => `<label><input type="radio" name="agMotivo" value="${m}" ${motivo === m ? 'checked' : ''}> ${m}</label>`).join('')}</div></section>`
      + recusa(aviso) + '<p class="ag-dica">O horário volta a ficar livre. A reserva fica no histórico. Nenhuma mensagem sai sozinha: a mensagem pronta fica no campo para você revisar.</p>';
  }

  const api = { Mensagens, CONVENIOS, MOTIVOS_DA_RESERVA, LIMITE_DE_RESERVAS, htmlReservas, htmlReservar, htmlDesmarcarReserva, htmlRodapeReservar, htmlRodapeDesmarcarReserva, respostaDoLembrete, quandoPorExtenso, gradeDoMes, mesesParaEscolher, nomeDoMes, fimDoMes, tituloDoDia, doDia, htmlCalendario, htmlSlots, htmlFiltros, rotuloDoDia, horaFalada, profissionalCurto, comQuem, opcoesDeAtendimento, profissionaisDe, juntarVagas, porDia, diaDe };
  if (typeof module !== 'undefined' && module.exports) { module.exports = api; return; }

  // =========================================================================================================
  // A TELA
  // =========================================================================================================
  function mount({ current: atual, $, esc, api: chamar, own, run, toast, refresh }) {
    const hojeBr = () => diaDe(new Date().toISOString());
    const icone = { ok: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M5 12l4 4 10-10"/></svg>', volta: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M15 6l-6 6 6 6"/></svg>',
      seta: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M5 12h14M13 6l6 6-6 6"/></svg>', ant: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M15 6l-6 6 6 6"/></svg>',
      prox: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M9 6l6 6-6 6"/></svg>' };

    // A aba Agenda do painel do contato ganha a agenda (o que havia nela — a especialidade da conversa — fica embaixo).
    const pane = document.querySelector('[data-side-pane="agenda"]');
    pane.insertAdjacentHTML('afterbegin', '<div id="agendaConversa" class="ag" aria-live="polite"></div><div id="agendaConversaPe" class="ag-pe" hidden></div>');
    document.getElementById('conversationAppointments')?.setAttribute('hidden', '');
    // "Especialidade do atendimento" é do contato, não da agenda (uma porta por pergunta): vai para a aba Paciente.
    const especialidade = document.getElementById('conversationSpecialty')?.closest('.contact-section');
    if (especialidade) document.querySelector('[data-side-pane="patient"]')?.append(especialidade);
    // "Mensagem pronta. Revise e toque em enviar." acima do campo.
    $('replyForm').insertAdjacentHTML('beforebegin', '<p id="mensagemPronta" class="ag-pronta" role="status" hidden><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M5 12l4 4 10-10"/></svg>Mensagem pronta. Revise e toque em enviar.</p>');
    // A faixa some quando a secretária mexe no texto, quando o campo esvazia (mensagem enviada) e no envio.
    $('replyText').addEventListener('input', e => { if (e.isTrusted || !$('replyText').value.trim()) marcarPronta(false); });
    $('replyForm').addEventListener('submit', () => marcarPronta(false));
    // O painel do contato alarga quando a aba Agenda está à vista (a agenda precisa de ~380 px).
    const alargar = () => $('contactPanel').classList.toggle('ag-larga', !pane.hidden);
    document.addEventListener('click', e => { if (e.target.closest('[data-side-tab]')) setTimeout(alargar, 0); });
    alargar();

    let st = null; // o estado da aba, preso a UMA conversa (troca de conversa = estado novo)
    const corpo = () => $('agendaConversa'), pe = () => $('agendaConversaPe');
    const valido = s => s && st === s && atual()?.id === s.id;

    function novo(c) {
      return { id: c.id, tela: 'lista', carregando: true, erro: '', contexto: null, fichas: [], catalogo: null, opcao: null, profissionalId: '',
        vagas: null, buscando: false, mes: hojeBr().slice(0, 8) + '01', dia: null, meses: {}, carregandoMes: false, alvo: null, remarcar: null, ofertaRemarcar: null,
        desmarcar: null, motivo: '', outroMotivo: '', feito: null, aviso: '', enviando: false,
        // Reserva de horário SEM FICHA (nov/2026): as reservas deste telefone e o formulário (só o nome e particular/convênio).
        reservas: [], nome: c.name || '', via: 'Particular', convenio: CONVENIOS[0], reservaRemarcar: null, reservaDesmarcar: null };
    }

    // ---- abrir (botão Agenda, "Agendar", "Remarcar" do aviso) ----
    async function abrir({ remarcar } = {}) {
      const c = atual(); if (!c) return;
      // No notebook e no monitor largo o painel já está ao lado da conversa; só quando a largura o esconde (≤ 1279 px) ele abre
      // por cima (e, no celular, em folha de tela cheia).
      const painel = $('contactPanel'); painel.hidden = false;
      if (getComputedStyle(painel).display === 'none') { painel.classList.add('is-open'); $('toggleDetails')?.setAttribute('aria-expanded', 'true'); }
      document.querySelector('[data-side-tab="agenda"]')?.click(); alargar();
      if (!st || st.id !== c.id) { st = novo(c); await carregar(st); }
      if (remarcar && valido(st)) { const a = (st.contexto?.appointments || []).find(x => x.id === remarcar) || proximoHorario(); if (a) await comecarRemarcar(a); }
      desenhar(); topo();
    }
    function topo() { const rolante = pane.closest('.contact-panel'); if (rolante) rolante.scrollTop = 0; pane.scrollTop = 0; }
    function proximoHorario() { return (st?.contexto?.appointments || []).filter(a => a.status === 'scheduled').sort((a, b) => new Date(a.startsAt) - new Date(b.startsAt))[0]; }

    async function carregar(s) {
      s.carregando = true; s.erro = ''; desenhar();
      try {
        const [fichas, contexto] = await Promise.all([chamar('conversations/' + encodeURIComponent(s.id) + '/patients'), chamar('conversations/' + encodeURIComponent(s.id) + '/clinic-context')]);
        if (!valido(s)) return;
        s.fichas = fichas; s.contexto = contexto;
        // A ponte marcou a ÚNICA ficha deste telefone e o servidor já a vinculou (com a trilha): relê a conversa.
        if (!atual().patientId && fichas.filter(f => f.autoVincular).length === 1) { await refresh(); if (!valido(s)) return; }
        const c = atual();
        // Sem ficha a agenda também abre (nov/2026, "reserva de horário sem ficha", passo 1): vagas e "Enviar estes
        // horários" não dependem de quem pergunta — a ponte busca com patientId 0. Marcar continua pedindo a ficha.
        const historia = await chamar('conversations/' + encodeURIComponent(s.id) + '/booking');
        if (!valido(s)) return;
        if (historia.enabled) {
          s.catalogo = await chamar('conversations/' + encodeURIComponent(s.id) + '/booking/catalog');
          if (!valido(s)) return;
          const opcoes = opcoesDeAtendimento(s.catalogo);
          s.opcao = opcoes.find(o => o.rotulo === c.specialtyName) || opcoes[0] || null;
          await lerReservas(s); if (!valido(s)) return;
        } else s.semMarcar = 'Marcar horário novo ainda não está habilitado nesta instalação.';
      } catch (e) { if (valido(s)) s.erro = e.message; }
      finally { if (valido(s)) { s.carregando = false; desenhar(); if (s.catalogo && own(atual()) && !atual().closed) void buscarVagas(s); } }
    }

    // ---- vagas: uma busca por profissional elegível (a ponte calcula; o CRM só junta e ordena) ----
    // A janela das "próximas vagas": 60 dias (o teto da busca da agenda, BuscaDeVagas.DiasMaximos), como nos apps.
    const DIAS_DA_JANELA = 59;
    const fimDaJanela = () => { const f = new Date(hojeBr() + 'T12:00:00Z'); f.setUTCDate(f.getUTCDate() + DIAS_DA_JANELA); return f.toISOString().slice(0, 10); };
    async function consultarVagas(s, de, ate) {
      const c = atual();
      const lista = s.profissionalId ? profissionaisDe(s.catalogo, s.opcao).filter(p => String(p.id) === String(s.profissionalId)) : profissionaisDe(s.catalogo, s.opcao).slice(0, 6);
      const versao = (await chamar('conversations/' + encodeURIComponent(s.id))).version;
      const resultados = [];
      for (const p of lista) { // em fila: cada busca grava a oferta da conversa
        const oferta = await chamar('conversations/' + encodeURIComponent(s.id) + '/booking/slots', { version: versao, query: {
          phone: '', patientId: c.patientId || 0, professionalId: p.id, roomId: null, serviceCode: s.opcao.servico, specialtyCode: s.opcao.especialidade,
          duration: p.duration || 30, from: de, through: ate, after: '06:00:00', before: '22:00:00', weekdays: [0, 1, 2, 3, 4, 5, 6] } });
        if (!valido(s)) return null;
        resultados.push({ profissional: p, ofertaId: oferta.id, inicios: oferta.slots.slots });
      }
      return juntarVagas(resultados);
    }
    async function buscarVagas(s) {
      if (!valido(s) || !s.opcao || !s.catalogo) return;
      const c = atual(); if (!own(c) || c.closed) return;
      s.buscando = true; s.meses = {}; desenhar();
      try { const vagas = await consultarVagas(s, hojeBr(), fimDaJanela()); if (vagas) s.vagas = vagas; }
      catch (e) { if (valido(s)) s.aviso = e.message; }
      finally { if (valido(s)) { s.buscando = false; desenhar(); } }
    }
    /**
     * As vagas do MÊS do calendário. Mês dentro da janela das próximas vagas: as que já vieram. Mês mais à frente: uma busca
     * só dele (de hoje ou do dia 1 até o último dia), guardada — trocar de mês não muda a altura, só os pontos.
     */
    function vagasDoMes(s) {
      if (s.remarcar) return (s.ofertaRemarcar?.slots || []).map(inicio => ({ inicio, profissional: s.remarcar.professional, ofertaId: s.ofertaRemarcar.id })).filter(v => diaDe(v.inicio).slice(0, 7) === s.mes.slice(0, 7));
      if (s.meses[s.mes]) return s.meses[s.mes];
      if (s.vagas && fimDoMes(s.mes) <= fimDaJanela()) return s.vagas.filter(v => diaDe(v.inicio).slice(0, 7) === s.mes.slice(0, 7));
      return null;
    }
    async function buscarMes(s) {
      if (!valido(s) || s.remarcar || vagasDoMes(s) || s.carregandoMes || !s.opcao) return;
      const mes = s.mes; s.carregandoMes = true; desenhar();
      try {
        const de = mes > hojeBr() ? mes : hojeBr();
        const vagas = await consultarVagas(s, de, fimDoMes(mes));
        if (vagas) s.meses[mes] = vagas;
      } catch (e) { if (valido(s)) s.aviso = e.message; }
      finally { if (valido(s)) { s.carregandoMes = false; desenhar(); if (s.mes !== mes) void buscarMes(s); } }
    }

    // ---- remarcar: a busca da ponte para AQUELE horário (mesmo profissional e atendimento) ----
    async function comecarRemarcar(a) {
      const s = st, c = atual(); if (!valido(s)) return;
      if (!own(c) || c.closed) { toast('Assuma a conversa antes de remarcar.'); return; }
      s.remarcar = a; s.tela = 'lista'; s.dia = null; s.mes = hojeBr().slice(0, 8) + '01'; s.aviso = ''; desenhar();
      try {
        const versao = (await chamar('conversations/' + encodeURIComponent(s.id))).version;
        const amanha = new Date(Date.now() + 36e5); // a partir de agora: a ponte devolve as próximas vagas do mesmo profissional
        const oferta = await chamar('conversations/' + encodeURIComponent(s.id) + '/scheduling/slots', { version: versao, appointmentId: a.id, patientId: a.patientId, from: amanha.toISOString() });
        if (!valido(s) || s.remarcar !== a) return;
        s.ofertaRemarcar = oferta;
      } catch (e) { if (valido(s)) s.aviso = e.message; }
      finally { if (valido(s)) desenhar(); }
    }
    const vagasAtuais = s => s.remarcar ? (s.ofertaRemarcar?.slots || []).map(inicio => ({ inicio, profissional: s.remarcar.professional, ofertaId: s.ofertaRemarcar.id })) : (s.vagas || []);

    // ---- confirmar (marcar ou remarcar) e desmarcar ----
    async function confirmar() {
      const s = st, c = atual(); if (!valido(s) || !s.alvo || s.enviando) return;
      s.enviando = true; s.aviso = ''; desenhar();
      const caminho = 'conversations/' + encodeURIComponent(s.id);
      try {
        if (s.remarcar) {
          const antes = s.remarcar;
          await chamar(caminho + '/scheduling/reschedule', { offerId: s.ofertaRemarcar.id, startsAt: s.alvo.inicio, patientConfirmed: true });
          s.feito = { titulo: 'Remarcado', linha: `${rotuloDoDia(diaDe(s.alvo.inicio), hojeBr())} · ${horaDe(s.alvo.inicio)} · ${antes.specialtyName || ''} · ${profissionalCurto(antes.professional)}` };
          pronta(Mensagens.remarcado({ paciente: c.patientName || c.name, servico: antes.specialtyName || 'consulta', antes: antes.startsAt, inicio: s.alvo.inicio, profissional: antes.professional }, hojeBr()));
        } else {
          // Marcar = reservar a vaga e confirmar no Clinica, no mesmo toque (o resumo É a confirmação explícita).
          await chamar(caminho + '/booking/hold', { offerId: s.alvo.ofertaId, startsAt: s.alvo.inicio });
          try { await chamar(caminho + '/booking/confirm', { offerId: s.alvo.ofertaId, patientConfirmed: true }); }
          catch (e) { try { await chamar(caminho + '/booking/release', { offerId: s.alvo.ofertaId }); } catch { /* a reserva vence sozinha em 5 min */ } throw e; }
          s.feito = { titulo: 'Marcado', linha: `${rotuloDoDia(diaDe(s.alvo.inicio), hojeBr())} · ${horaDe(s.alvo.inicio)} · ${s.opcao.rotulo} · ${profissionalCurto(s.alvo.profissional)}` };
          pronta(Mensagens.marcado({ paciente: c.patientName || c.name, servico: s.opcao.rotulo, inicio: s.alvo.inicio, profissional: s.alvo.profissional }, hojeBr()));
        }
        s.tela = 'feito'; s.remarcar = null; s.ofertaRemarcar = null; s.alvo = null; s.vagas = null;
        await recarregarHorarios(s);
      } catch (e) { if (valido(s)) s.aviso = e.message; }
      finally { if (valido(s)) { s.enviando = false; desenhar(); } }
    }
    async function desmarcar() {
      const s = st, c = atual(); if (!valido(s) || !s.desmarcar || s.enviando) return;
      const motivo = s.motivo === 'Outro motivo' ? s.outroMotivo.trim() : s.motivo;
      if (motivo.length < 3) { s.aviso = 'Escreva o motivo do cancelamento.'; desenhar(); return; }
      s.enviando = true; s.aviso = ''; desenhar();
      try {
        const a = s.desmarcar;
        const r = await chamar('conversations/' + encodeURIComponent(s.id) + '/scheduling/cancel', { appointmentId: a.id, patientId: a.patientId, reason: motivo, patientConfirmed: true });
        s.feito = { titulo: 'Desmarcado', linha: `${rotuloDoDia(diaDe(a.startsAt), hojeBr())} · ${horaDe(a.startsAt)} · ${a.specialtyName || ''} · ${profissionalCurto(a.professional)} · motivo: ${motivo.toLowerCase()}`, avisos: r.warnings || [] };
        pronta(Mensagens.desmarcado({ paciente: c.patientName || c.name, inicio: a.startsAt, profissional: a.professional }, hojeBr()));
        s.tela = 'feito'; s.desmarcar = null; s.vagas = null;
        await recarregarHorarios(s);
      } catch (e) { if (valido(s)) s.aviso = e.message; }
      finally { if (valido(s)) { s.enviando = false; desenhar(); } }
    }
    async function recarregarHorarios(s) {
      try { s.contexto = await chamar('conversations/' + encodeURIComponent(s.id) + '/clinic-context'); } catch { /* a lista se atualiza no próximo ciclo */ }
      try { await refresh(); } catch { /* idem */ }
    }

    // ---- a RESERVA SEM FICHA (nov/2026): só o nome e particular/convênio; o telefone é o da conversa (o servidor põe) ----
    async function lerReservas(s) {
      try { s.reservas = (await chamar('conversations/' + encodeURIComponent(s.id) + '/reservations')).items || []; }
      catch { s.reservas = []; /* ponte antiga: a aba continua com vagas e "Enviar estes horários" */ }
    }
    const reservasAbertas = s => (s.reservas || []).filter(r => r.status === 'reserved' && new Date(r.startsAt) > Date.now())
      .sort((a, b) => new Date(a.startsAt) - new Date(b.startsAt));
    const viaDa = r => r.private ? 'Particular' : (r.insurance || 'Convênio');
    function rotuloDoServico(s, r) {
      const o = s.catalogo ? opcoesDeAtendimento(s.catalogo).find(x => x.servico === r.serviceCode && (x.especialidade || null) === (r.specialtyCode || null)) : null;
      return o?.rotulo || 'Atendimento';
    }
    function comecarRemarcarReserva(r) {
      const s = st, c = atual(); if (!valido(s)) return;
      if (!own(c) || c.closed) { toast('Assuma a conversa antes de remarcar.'); return; }
      // Remarcar a reserva = o mesmo atendimento e a mesma profissional, outro horário (a mesma reserva, o mesmo número).
      const o = s.catalogo ? opcoesDeAtendimento(s.catalogo).find(x => x.servico === r.serviceCode && (x.especialidade || null) === (r.specialtyCode || null)) : null;
      if (o) s.opcao = o;
      s.profissionalId = String(r.professionalId); s.reservaRemarcar = r; s.tela = 'lista'; s.dia = null; s.vagas = null; s.meses = {}; s.aviso = '';
      desenhar(); topo(); void buscarVagas(s);
    }
    async function reservar() {
      const s = st, c = atual(); if (!valido(s) || !s.alvo || s.enviando) return;
      const caminho = 'conversations/' + encodeURIComponent(s.id) + '/reservations';
      const r0 = s.reservaRemarcar;
      if (!r0 && !s.nome.trim()) { s.aviso = 'Informe o nome que a pessoa deu na conversa.'; desenhar(); return; }
      s.enviando = true; s.aviso = ''; desenhar();
      try {
        const a = s.alvo;
        if (r0) {
          const r = await chamar(caminho + '/' + r0.id + '/reschedule', { revision: r0.revision, startsAt: a.inicio });
          s.feito = { titulo: 'Reserva remarcada', linha: `${rotuloDoDia(diaDe(r.startsAt), hojeBr())} · ${horaDe(r.startsAt)} · ${rotuloDoServico(s, r)} · ${profissionalCurto(r.professionalName)} · sem ficha` };
          pronta(Mensagens.reservaRemarcada({ nome: r.name, servico: rotuloDoServico(s, r), antes: r0.startsAt, inicio: r.startsAt, profissional: r.professionalName }, hojeBr()));
        } else {
          const prof = (s.catalogo?.professionals || []).find(p => p.id === a.profissionalId);
          const particular = s.via === 'Particular';
          const r = await chamar(caminho, { name: s.nome.trim(), professionalId: a.profissionalId, roomId: null, serviceCode: s.opcao.servico,
            specialtyCode: s.opcao.especialidade, duration: prof?.duration || 30, startsAt: a.inicio, private: particular, insurance: particular ? null : s.convenio });
          s.feito = { titulo: 'Reservado', linha: `${rotuloDoDia(diaDe(r.startsAt), hojeBr())} · ${horaDe(r.startsAt)} · ${s.opcao.rotulo} · ${profissionalCurto(r.professionalName)} · ${viaDa(r)} · sem ficha` };
          pronta(Mensagens.reserva({ nome: r.name, servico: s.opcao.rotulo, inicio: r.startsAt, profissional: r.professionalName, convenio: particular ? null : r.insurance }, hojeBr()));
        }
        s.tela = 'feito'; s.alvo = null; s.reservaRemarcar = null; s.vagas = null; s.meses = {};
        await lerReservas(s); try { await refresh(); } catch { /* a conversa se atualiza no próximo ciclo */ }
      } catch (e) { if (valido(s)) s.aviso = e.message; }
      finally { if (valido(s)) { s.enviando = false; desenhar(); } }
    }
    async function desmarcarReserva() {
      const s = st; if (!valido(s) || !s.reservaDesmarcar || !s.motivo || s.enviando) return;
      s.enviando = true; s.aviso = ''; desenhar();
      try {
        const r0 = s.reservaDesmarcar;
        const r = await chamar('conversations/' + encodeURIComponent(s.id) + '/reservations/' + r0.id + '/cancel', { revision: r0.revision, reason: s.motivo });
        s.feito = { titulo: 'Reserva desmarcada', linha: `${rotuloDoDia(diaDe(r.startsAt), hojeBr())} · ${horaDe(r.startsAt)} · ${rotuloDoServico(s, r)} · motivo: ${s.motivo.toLowerCase()}` };
        pronta(Mensagens.reservaCancelada({ nome: r.name, inicio: r.startsAt }, hojeBr()));
        s.tela = 'feito'; s.reservaDesmarcar = null; s.vagas = null; s.meses = {};
        await lerReservas(s); try { await refresh(); } catch { /* idem */ }
      } catch (e) { if (valido(s)) s.aviso = e.message; }
      finally { if (valido(s)) { s.enviando = false; desenhar(); } }
    }

    // ---- a mensagem pronta: vai para o campo, a secretária revisa e envia ----
    function pronta(texto) {
      const campo = $('replyText');
      if (campo.value.trim() && campo.value.trim() !== texto) campo.value = campo.value.trimEnd() + '\n\n' + texto; else campo.value = texto;
      campo.dispatchEvent(new Event('input', { bubbles: true })); marcarPronta(true);
      if (matchMedia('(max-width: 760px)').matches) fecharFolha();
    }
    function marcarPronta(on) { const b = $('mensagemPronta'); if (b) b.hidden = !on; $('replyText').classList.toggle('ag-realce', on); }
    function fecharFolha() { $('contactPanel').classList.remove('is-open'); $('toggleDetails')?.setAttribute('aria-expanded', 'false'); }
    function enviarHorarios() {
      const s = st, c = atual(); if (!valido(s)) return;
      const vagas = vagasAtuais(s); if (!vagas.length) { toast('Nenhuma vaga para sugerir agora.'); return; }
      const prof = s.remarcar ? s.remarcar.professional : s.profissionalId ? s.catalogo.professionals.find(p => String(p.id) === String(s.profissionalId))?.name : null;
      pronta(Mensagens.horarios({ paciente: c.patientName || c.name, servico: s.remarcar ? (s.remarcar.specialtyName || 'consulta') : s.opcao.rotulo, profissional: prof, vagas: vagas.map(v => ({ inicio: v.inicio, profissional: v.profissional })) }, hojeBr()));
    }

    // =====================================================================================================
    // O DESENHO
    // =====================================================================================================
    function desenhar() {
      const s = st, c = atual(), el = corpo(); if (!el) return;
      pe().hidden = true; pe().innerHTML = ''; pane.classList.remove('ag-decidindo');
      if (!s || !c || s.id !== c.id) { el.innerHTML = ''; return; }
      if (s.carregando) { el.innerHTML = '<p class="ag-vazio">Consultando a agenda da clínica…</p>'; return; }
      if (s.erro) { el.innerHTML = `<div class="ag-aviso ag-er"><b>Não foi possível abrir a agenda</b><span>${esc(s.erro)}</span><div class="ag-acoes"><button type="button" class="ag-btn ag-mini" data-ag="recarregar">Tentar de novo</button></div></div>`; return; }
      let h = secaoFicha(s, c);
      const podeMexer = own(c) && !c.closed;
      if (!c.patientId) {
        // Sem ficha (reserva de horário sem ficha, nov/2026): as vagas, o calendário, "Enviar estes horários" e RESERVAR só com o nome.
        if (s.tela === 'resumo' && s.alvo) { el.innerHTML = h + telaReservar(s); rodape(htmlRodapeReservar({ remarcando: !!s.reservaRemarcar, enviando: s.enviando })); return; }
        if (s.tela === 'desmarcar' && s.reservaDesmarcar) { el.innerHTML = h + telaDesmarcarReserva(s); rodape(htmlRodapeDesmarcarReserva({ motivo: s.motivo, enviando: s.enviando })); return; }
        if (s.tela === 'feito' && s.feito) { el.innerHTML = h + telaFeito(s); rodape(`<button type="button" class="ag-btn" data-ag="voltar">Ver a agenda</button><button type="button" class="ag-btn ag-pri" data-ag="ir-mensagem">Ir para a mensagem</button>`); return; }
        h += secaoReservas(s, podeMexer);
        if (!podeMexer) h += '<p class="ag-dica">Assuma a conversa para consultar as vagas e reservar daqui.</p>';
        else h += secaoMarcar(s);
        el.innerHTML = h; return;
      }
      if (!podeMexer) h += '<p class="ag-dica">Assuma a conversa para marcar, remarcar ou desmarcar daqui.</p>';
      if (s.tela === 'resumo' && s.alvo) { el.innerHTML = h + telaResumo(s, c); rodape(`<button type="button" class="ag-btn" data-ag="voltar">Voltar</button><button type="button" class="ag-btn ag-pri" data-ag="confirmar" ${s.enviando ? 'disabled' : ''}>${s.enviando ? 'Gravando…' : s.remarcar ? 'Remarcar' : 'Marcar'}</button>`); return; }
      if (s.tela === 'desmarcar' && s.desmarcar) { el.innerHTML = h + telaDesmarcar(s); rodape(`<button type="button" class="ag-btn" data-ag="voltar">Voltar</button><button type="button" class="ag-btn ag-perigo ag-cheio" data-ag="desmarcar" ${!s.motivo || s.enviando ? 'disabled' : ''}>${s.enviando ? 'Desmarcando…' : 'Desmarcar'}</button>`); return; }
      if (s.tela === 'feito' && s.feito) { el.innerHTML = h + telaFeito(s); rodape(`<button type="button" class="ag-btn" data-ag="voltar">Ver a agenda</button><button type="button" class="ag-btn ag-pri" data-ag="ir-mensagem">Ir para a mensagem</button>`); return; }
      h += secaoHorarios(s, c, podeMexer);
      if (podeMexer) h += secaoMarcar(s);
      el.innerHTML = h;
    }
    // Nas telas de decisão (resumo, desmarcar, feito) só a decisão aparece, com os botões presos embaixo do painel.
    function rodape(html) { pe().hidden = false; pe().innerHTML = html; pane.classList.add('ag-decidindo'); }

    function secaoFicha(s, c) {
      let h = '<section class="ag-sec"><h3>Paciente</h3>';
      if (c.patientId) {
        const f = s.fichas.find(x => x.id === c.patientId);
        const auto = (c.audit || []).slice().reverse().find(a => /ficha/i.test(a.action))?.action?.startsWith('Ficha vinculada pelo telefone');
        const extra = f ? [`Ficha ${f.id}`, f.birthDate ? 'nasc. ' + f.birthDate.split('-').reverse().join('/') : '', f.insurance].filter(Boolean).join(' · ') : `Ficha ${c.patientId}`;
        h += auto
          ? `<div class="ag-cartao ag-ficha"><span class="ag-ok">${icone.ok}</span><div><b>${esc(c.patientName)}</b><small>${esc(extra)}</small><small class="ag-auto">Vinculada pelo telefone: é a única ficha com este número.</small><button type="button" class="ag-btn ag-txt ag-mini ag-trocar" data-patient-search>Não é esta pessoa? Trocar</button></div></div>`
          : `<div class="ag-cartao ag-ficha"><span class="ag-ok">${icone.ok}</span><div><b>${esc(c.patientName)}</b><small>${esc(extra)}</small></div><button type="button" class="ag-btn ag-txt ag-mini" data-patient-search>Trocar</button></div>`;
      } else {
        const doTelefone = s.fichas.filter(f => f.phoneMatch);
        if (doTelefone.length === 0) h += `<div class="ag-cartao ag-ficha"><div><b>${esc(c.name || 'Sem nome')}</b> <span class="ag-selo ag-neu">Sem ficha</span><small>Nenhuma ficha com este número. Dá para reservar só com o nome; o cadastro fica para o balcão.</small><button type="button" class="ag-btn ag-txt ag-mini ag-trocar" data-patient-search>Buscar ficha</button></div></div>`;
        else h += `<div class="ag-aviso"><b>Confira a ficha antes de marcar</b><span>Este número aparece em ${doTelefone.length} ${doTelefone.length === 1 ? 'ficha' : 'fichas'}. A conversa continua normalmente.</span>`
          + doTelefone.map(f => `<div class="ag-candidata"><div><b>${esc(f.name)}</b><small>${esc([f.birthDate ? 'nasc. ' + f.birthDate.split('-').reverse().join('/') : '', f.documentEnd ? 'CPF final ' + f.documentEnd : '', f.upcoming?.[0] ? 'horário ' + rotuloDoDia(diaDe(f.upcoming[0].startsAt), hojeBr()) : 'sem horário'].filter(Boolean).join(' · '))}</small></div><button type="button" class="ag-btn ag-mini" data-patient-confirm="${f.id}">É esta</button></div>`).join('')
          + `<div class="ag-acoes"><button type="button" class="ag-btn ag-txt ag-mini" data-patient-search>Buscar outra ficha</button></div></div>`;
      }
      return h + '</section>';
    }
    // As mesmas palavras da agenda do balcão (CLAUDE.md, regra 2): "Não vem — remarcar", nunca "Confirmou" para quem não vem.
    const SITUACAO = a => a.answer === 'not-coming' ? ['ag-av', 'Não vem — remarcar'] : a.answer === 'confirmed' ? ['ag-ok', 'Confirmou'] : ['ag-neu', 'Marcado'];
    function secaoHorarios(s, c, podeMexer) {
      const lista = (s.contexto?.appointments || []).filter(a => a.patientId === c.patientId && a.status === 'scheduled' && new Date(a.startsAt) > Date.now() - 2 * 36e5)
        .sort((a, b) => new Date(a.startsAt) - new Date(b.startsAt));
      let h = `<section class="ag-sec"><h3>Horários de ${esc(primeiroNome(c.patientName))}</h3>`;
      if (!lista.length) return h + '<p class="ag-vazio">Sem horário marcado.</p></section>';
      return h + '<div class="ag-lista">' + lista.map(a => { const [tom, rot] = SITUACAO(a);
        return `<div class="ag-item ${s.remarcar?.id === a.id ? 'ag-marca' : ''}"><div class="ag-linha"><div><b>${esc(rotuloDoDia(diaDe(a.startsAt), hojeBr()))} · ${esc(horaDe(a.startsAt))}</b><small>${esc([a.specialtyName, profissionalCurto(a.professional)].filter(Boolean).join(' · '))}</small></div><span class="ag-selo ${tom}">${esc(rot)}</span></div>`
          + (podeMexer ? `<div class="ag-acoes"><button type="button" class="ag-btn ag-mini" data-ag="remarcar" data-id="${a.id}">Remarcar</button><button type="button" class="ag-btn ag-mini ag-perigo" data-ag="pedir-desmarcar" data-id="${a.id}">Desmarcar</button></div>` : '') + '</div>'; }).join('') + '</div></section>';
    }
    function secaoMarcar(s) {
      if (s.semMarcar && !s.remarcar) return `<p class="ag-dica">${esc(s.semMarcar)}</p>`;
      const semFicha = !atual().patientId;
      let h = `<section class="ag-sec"><h3>${s.remarcar ? 'Novo horário' : !semFicha ? 'Marcar horário' : s.reservaRemarcar ? 'Novo horário da reserva' : reservasAbertas(s).length ? 'Outro horário' : 'Reservar horário'}</h3>`;
      if (s.reservaRemarcar) h += `<div class="ag-modo">Remarcando a reserva de ${esc(rotuloDoDia(diaDe(s.reservaRemarcar.startsAt), hojeBr()))} ${esc(horaDe(s.reservaRemarcar.startsAt))}: escolha o novo horário <button type="button" class="ag-btn ag-txt ag-mini" data-ag="cancelar-remarcar">Cancelar</button></div>`;
      if (s.remarcar) h += `<div class="ag-modo">Remarcando ${esc(rotuloDoDia(diaDe(s.remarcar.startsAt), hojeBr()))} ${esc(horaDe(s.remarcar.startsAt))}: escolha o novo horário <button type="button" class="ag-btn ag-txt ag-mini" data-ag="cancelar-remarcar">Cancelar</button></div>`;
      else if (s.catalogo) {
        const profs = s.opcao ? profissionaisDe(s.catalogo, s.opcao) : [];
        const ficha = s.fichas.find(x => x.id === atual().patientId), prof = profs.find(p => String(p.id) === String(s.profissionalId)) || profs[0];
        h += htmlFiltros({ opcoes: opcoesDeAtendimento(s.catalogo), opcaoChave: s.opcao?.chave, profissionais: profs, profissionalId: s.profissionalId,
          convenio: ficha?.insurance, rotulo: s.opcao?.rotulo, duracao: prof ? (prof.duration || 30) : null });
      }
      h += '</section>';
      if (s.aviso) h += `<div class="ag-aviso ag-er" role="alert"><b>A agenda recusou</b><span>${esc(s.aviso)}</span></div>`;
      const vagas = vagasAtuais(s);
      if (s.buscando || (!s.remarcar && s.vagas === null && !s.aviso) || (s.remarcar && !s.ofertaRemarcar && !s.aviso)) return h + '<p class="ag-vazio">Buscando vagas…</p>';
      h += `<section class="ag-sec"><h3>Próximas vagas ${vagas.length ? '<button type="button" class="ag-btn ag-txt ag-mini" data-ag="enviar-horarios">Enviar estes horários</button>' : ''}</h3><div class="ag-proximas">`
        + (vagas.slice(0, 3).map((v, i) => `<button type="button" class="ag-vaga" data-ag="escolher" data-i="${i}"><span><b>${esc(rotuloDoDia(diaDe(v.inicio), hojeBr()))} · ${esc(horaDe(v.inicio))}</b> <small>${esc(profissionalCurto(v.profissional))}</small></span>${icone.seta}</button>`).join('') || '<p class="ag-vazio">Sem vaga nos próximos 60 dias para esta escolha.</p>') + '</div></section>';
      const doMes = vagasDoMes(s), carregando = !doMes;
      if (carregando && !s.carregandoMes) void buscarMes(s);
      h += `<section class="ag-sec"><h3>Escolher o dia</h3>${htmlCalendario({ mes: s.mes, hoje: hojeBr(), diasComVaga: new Set((doMes || []).map(v => diaDe(v.inicio))), dia: s.dia, carregando })}</section>`;
      if (s.dia && doMes) h += htmlSlots({ dia: s.dia, vagas: doDia(doMes, s.dia, !s.profissionalId && !s.remarcar), profissionalFixo: !!(s.profissionalId || s.remarcar) });
      return h;
    }
    function telaResumo(s, c) {
      const a = s.alvo, rm = s.remarcar, ficha = s.fichas.find(x => x.id === c.patientId);
      const conflito = (s.contexto?.appointments || []).find(x => x.patientId === c.patientId && x.status === 'scheduled' && x.id !== rm?.id && diaDe(x.startsAt) === diaDe(a.inicio));
      const quando = `${rotuloDoDia(diaDe(a.inicio), hojeBr())} · ${horaDe(a.inicio)}`;
      return `<button type="button" class="ag-btn ag-txt ag-mini ag-voltar" data-ag="voltar">${icone.volta} Voltar aos horários</button>
        <section class="ag-sec"><h3>${rm ? 'Confirmar a remarcação' : 'Confirmar o horário'}</h3><div class="ag-cartao ag-resumo"><dl>
        <dt>Paciente</dt><dd>${esc(c.patientName)} <span class="ag-selo ag-ok">ficha ${c.patientId}</span></dd>
        <dt>Quando</dt><dd>${rm ? `<span class="ag-de-para"><s>${esc(rotuloDoDia(diaDe(rm.startsAt), hojeBr()))} ${esc(horaDe(rm.startsAt))}</s>${icone.seta}${esc(quando)}</span>` : esc(quando)}</dd>
        <dt>Com</dt><dd>${esc(a.profissional)}</dd><dt>O quê</dt><dd>${esc(rm ? rm.specialtyName || 'Consulta' : s.opcao.rotulo)}</dd>${ficha?.insurance ? `<dt>Convênio</dt><dd>${esc(ficha.insurance)}</dd>` : ''}</dl></div></section>`
        + (conflito ? `<div class="ag-aviso ag-er"><b>${esc(primeiroNome(c.patientName))} já tem horário neste dia</b><span>${esc(rotuloDoDia(diaDe(conflito.startsAt), hojeBr()))} · ${esc(horaDe(conflito.startsAt))} · ${esc(conflito.specialtyName || '')}. Marcar mesmo assim só se for de propósito (ex.: consulta + sessão).</span></div>` : '')
        + (s.aviso ? `<div class="ag-aviso ag-er" role="alert"><b>A agenda recusou</b><span>${esc(s.aviso)}</span></div>` : '')
        + '<p class="ag-dica">Vai para a agenda da clínica, com as regras dela.</p>';
    }
    function telaDesmarcar(s) {
      const a = s.desmarcar;
      return `<button type="button" class="ag-btn ag-txt ag-mini ag-voltar" data-ag="voltar">${icone.volta} Voltar aos horários</button>
        <section class="ag-sec"><h3>Desmarcar o horário</h3><div class="ag-cartao"><b>${esc(rotuloDoDia(diaDe(a.startsAt), hojeBr()))} · ${esc(horaDe(a.startsAt))}</b><div class="ag-mudo">${esc([a.specialtyName, a.professional].filter(Boolean).join(' · '))}</div></div></section>
        <section class="ag-sec"><h3>Motivo (a agenda pede)</h3><div class="ag-motivos">${['Paciente pediu', 'A clínica precisou', 'Outro motivo'].map(m => `<label><input type="radio" name="agMotivo" value="${m}" ${s.motivo === m ? 'checked' : ''}> ${m}</label>`).join('')}
        ${s.motivo === 'Outro motivo' ? `<input class="ag-outro" data-ag-campo="outro" maxlength="300" placeholder="Qual o motivo?" value="${esc(s.outroMotivo)}">` : ''}</div></section>`
        + (s.aviso ? `<div class="ag-aviso ag-er" role="alert"><b>A agenda recusou</b><span>${esc(s.aviso)}</span></div>` : '')
        + '<p class="ag-dica">O horário volta a ficar livre e as guias são suspensas pela agenda da clínica. Nenhuma mensagem sai sozinha: a mensagem pronta fica no campo para você revisar.</p>';
    }
    // A reserva tem a cara da reserva na grade (opção A do dono): contorno tracejado azul e o selo "sem ficha".
    function secaoReservas(s, podeMexer) {
      return htmlReservas({ podeMexer, reservas: reservasAbertas(s).map(r => ({ id: r.id, quando: `${rotuloDoDia(diaDe(r.startsAt), hojeBr())} · ${horaDe(r.startsAt)}`,
        linha: [rotuloDoServico(s, r), profissionalCurto(r.professionalName), viaDa(r)].join(' · '), lembrete: r.reminder || '' })) });
    }
    function telaReservar(s) {
      const a = s.alvo, r = s.reservaRemarcar;
      return htmlReservar({ quando: `${rotuloDoDia(diaDe(a.inicio), hojeBr())} · ${horaDe(a.inicio)}`, de: r ? `${rotuloDoDia(diaDe(r.startsAt), hojeBr())} ${horaDe(r.startsAt)}` : null,
        profissional: a.profissional, oque: r ? rotuloDoServico(s, r) : s.opcao.rotulo, nome: s.nome, via: s.via, convenio: s.convenio, aviso: s.aviso });
    }
    function telaDesmarcarReserva(s) {
      const r = s.reservaDesmarcar;
      return htmlDesmarcarReserva({ quando: `${rotuloDoDia(diaDe(r.startsAt), hojeBr())} · ${horaDe(r.startsAt)}`, linha: [rotuloDoServico(s, r), r.professionalName].join(' · '), motivo: s.motivo, aviso: s.aviso });
    }
    function telaFeito(s) {
      return `<div class="ag-feito" role="status"><b>${icone.ok} ${esc(s.feito.titulo)}</b><span>${esc(s.feito.linha)}</span>${(s.feito.avisos || []).map(w => `<span class="ag-mudo">Atenção: ${esc(w)}</span>`).join('')}<span class="ag-mudo">Já está na agenda da clínica. A mensagem pronta está no campo da conversa: revise e envie.</span></div>`;
    }

    // ---- eventos ----
    document.addEventListener('click', e => {
      if (e.target.closest('[data-agenda-abrir]')) { e.preventDefault(); run(() => abrir()); return; }
      if (e.target.closest('[data-patient-agenda]')) { e.preventDefault(); e.stopImmediatePropagation(); run(() => abrir({ remarcar: true })); return; }
      const b = e.target.closest('[data-ag]'); if (!b || !st) return;
      const s = st, acao = b.dataset.ag, vagas = vagasAtuais(s);
      if (acao === 'recarregar') { st = novo(atual()); run(() => carregar(st)); return; }
      if (acao === 'voltar') { s.tela = 'lista'; s.aviso = ''; s.alvo = null; s.reservaDesmarcar = null; desenhar(); if (s.vagas === null && !s.remarcar) void buscarVagas(s); return; }
      if (acao === 'escolher') { s.alvo = vagas[Number(b.dataset.i)]; s.tela = 'resumo'; s.aviso = ''; desenhar(); topo(); return; }
      if (acao === 'escolher-dia') { s.alvo = doDia(vagasDoMes(s) || [], s.dia, !s.profissionalId && !s.remarcar)[Number(b.dataset.i)]; if (!s.alvo) return; s.tela = 'resumo'; s.aviso = ''; desenhar(); topo(); return; }
      if (acao === 'confirmar') { run(confirmar); return; }
      if (acao === 'desmarcar') { run(desmarcar); return; }
      if (acao === 'reservar') { run(reservar); return; }
      if (acao === 'desmarcar-reserva') { run(desmarcarReserva); return; }
      if (acao === 'via') { s.via = b.dataset.via; s.aviso = ''; desenhar(); return; }
      if (acao === 'remarcar-reserva') { const r = (s.reservas || []).find(x => String(x.id) === b.dataset.id); if (r) comecarRemarcarReserva(r); return; }
      if (acao === 'pedir-desmarcar-reserva') { s.reservaDesmarcar = (s.reservas || []).find(x => String(x.id) === b.dataset.id); s.motivo = ''; s.aviso = ''; s.tela = 'desmarcar'; desenhar(); topo(); return; }
      if (acao === 'ir-mensagem') { fecharFolhaNoCelular(); $('replyText').focus(); return; }
      if (acao === 'enviar-horarios') { enviarHorarios(); return; }
      if (acao === 'remarcar') { const a = (s.contexto?.appointments || []).find(x => String(x.id) === b.dataset.id); if (a) run(() => comecarRemarcar(a)); return; }
      if (acao === 'cancelar-remarcar') { s.remarcar = null; s.ofertaRemarcar = null; s.reservaRemarcar = null; s.aviso = ''; desenhar(); if (!s.vagas) void buscarVagas(s); return; }
      if (acao === 'pedir-desmarcar') { s.desmarcar = (s.contexto?.appointments || []).find(x => String(x.id) === b.dataset.id); s.motivo = ''; s.outroMotivo = ''; s.aviso = ''; s.tela = 'desmarcar'; desenhar(); return; }
      if (acao === 'mes' || acao === 'mes-hoje') {
        const meses = mesesParaEscolher(hojeBr()), atualI = meses.indexOf(s.mes);
        const novoMes = acao === 'mes-hoje' ? meses[0] : meses[Math.min(meses.length - 1, Math.max(0, atualI + Number(b.dataset.k)))];
        trocarMes(s, novoMes); return;
      }
      // O cabeçalho do calendário fica à vista: escolher o dia não rola a aba.
      if (acao === 'dia') { s.dia = b.dataset.dia; desenhar(); return; }
    });
    function trocarMes(s, mes) { if (!mes || mes === s.mes) return; s.mes = mes; s.dia = null; desenhar(); }
    function fecharFolhaNoCelular() { if (matchMedia('(max-width: 760px)').matches) fecharFolha(); }
    document.addEventListener('change', e => {
      const s = st; if (!s) return;
      if (e.target.name === 'agMotivo') { s.motivo = e.target.value; s.aviso = ''; desenhar(); return; }
      const campo = e.target.closest?.('[data-ag-campo]')?.dataset.agCampo; if (!campo) return;
      if (campo === 'mes') { trocarMes(s, e.target.value); return; }
      if (campo === 'convenio') { s.convenio = e.target.value; return; }
      if (campo === 'opcao') { s.opcao = opcoesDeAtendimento(s.catalogo).find(o => o.chave === e.target.value) || null; s.profissionalId = ''; s.dia = null; s.vagas = null; s.aviso = ''; void buscarVagas(s); }
      if (campo === 'profissional') { s.profissionalId = e.target.value; s.dia = null; s.vagas = null; s.aviso = ''; void buscarVagas(s); }
    });
    document.addEventListener('input', e => { if (st && e.target.dataset?.agCampo === 'outro') st.outroMotivo = e.target.value; if (st && e.target.dataset?.agCampo === 'nome') st.nome = e.target.value; });

    // Trocou de conversa ou de ficha: a aba recomeça na próxima vez que abrir (ou já, se estiver à vista).
    setInterval(() => {
      const c = atual(), aberta = !document.querySelector('[data-side-pane="agenda"]')?.hidden && !$('contactPanel').hidden;
      if (!c) { st = null; return; }
      if (st && (st.id !== c.id || (st.fichaVista ?? c.patientId) !== c.patientId)) { st = null; marcarPronta(false); }
      if (!st && aberta) { st = novo(c); st.fichaVista = c.patientId; run(() => carregar(st)); }
      else if (st) st.fichaVista = c.patientId;
    }, 700);
    return { abrir };
  }
  raiz.AgendaNaConversa = { ...api, mount };
})(typeof window !== 'undefined' ? window : globalThis);
