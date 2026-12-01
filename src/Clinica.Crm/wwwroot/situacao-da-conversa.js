'use strict';
// A SITUAÇÃO DA CONVERSA e os TIQUES (dez/2026, pedido do dono). Num lugar só, com teste (tests/situacao-da-conversa.test.cjs).
//
// Situação — a pergunta da recepção "quem já foi atendido?", que hoje se responde com notas internas "resolvido":
//   • resolved      → alguém marcou "Resolvido" e a pessoa não escreveu depois (o servidor limpa ao chegar mensagem);
//   • window-closed → WhatsApp sem resolução e sem mensagem da pessoa há 24 h: só um MODELO pode ir;
//   • attend        → o resto: a atender.
// O servidor manda `inboxState`; sem ele (servidor antigo), a tela calcula a mesma regra.
//
// Tiques — como no WhatsApp: relógio enquanto a Meta não confirma (enviando OU incerto), ✓ enviada, ✓✓ entregue,
// ✓✓ colorido lida. Só a falha DEFINITIVA (`failed`) mostra o aviso vermelho com "Reenviar".
(() => {
  const DIA = 86400000;
  const estados = ['attend', 'resolved', 'window-closed'];
  const rotulos = { attend: 'A atender', resolved: 'Resolvidos', 'window-closed': 'Janela fechada' };
  const selos = { attend: null, resolved: 'Resolvido', 'window-closed': 'Janela fechada' };

  function de(c, agora = Date.now()) {
    if (!c) return 'attend';
    if (estados.includes(c.inboxState)) return c.inboxState;
    if (c.resolvedAt) return 'resolved';
    const ultima = Date.parse(c.lastIncoming || '');
    if (c.channel !== 'sms' && Number.isFinite(ultima) && agora - ultima >= DIA) return 'window-closed';
    return 'attend';
  }

  /**
   * A conversa aparece nesta aba? "Resolvido" CONCLUI a conversa (servidor, pedido do dono), então a aba Resolvidos
   * mostra as concluídas resolvidas; A atender e Janela fechada só mostram as abertas (as encerradas por inatividade,
   * sem ninguém marcar, não entram em aba nenhuma — a busca ainda as acha).
   */
  const naAba = (c, aba, agora = Date.now()) => de(c, agora) === aba && (aba === 'resolved' || !c.closed);

  function contar(lista, agora = Date.now()) {
    const n = { attend: 0, resolved: 0, 'window-closed': 0 };
    for (const c of lista) { const s = de(c, agora); if (naAba(c, s, agora)) n[s]++; }
    return n;
  }

  /** O selo da linha: "Resolvido" (ou "Agendado", quando foi resolvido marcando horário), "Janela fechada" ou nenhum. */
  const selo = (c, agora = Date.now()) => {
    const s = de(c, agora);
    return s === 'resolved' ? (c.resolvedReason === 'scheduled' ? 'Agendado' : 'Resolvido') : selos[s];
  };

  /** O desenho do tique: clock (enviando ou sem confirmação), one (✓), two (✓✓), read (✓✓ colorido), failed. */
  function tique(status) {
    if (status === 'failed') return 'failed';
    if (status === 'seen') return 'read';
    if (status === 'delivered') return 'two';
    if (status === 'sending' || status === 'uncertain' || status === 'queued') return 'clock';
    return 'one';
  }

  /** A frase do tique (title e leitor de tela) — curta, sem pedir ação de quem lê. */
  const frases = { clock: 'Aguardando confirmação', one: 'Enviada', two: 'Entregue', read: 'Lida', failed: 'Não enviada' };
  const frase = status => frases[tique(status)];

  /**
   * Mostra o aviso vermelho "Não enviada · Reenviar" embaixo do balão? Só na falha DEFINITIVA, e só até alguém reenviar
   * (a nova mensagem leva `retryOf` = o Id da original). O incerto é só relógio.
   */
  const mostraFalha = (m, conversa) => m?.direction === 'out' && m.status === 'failed'
    && !(conversa?.messages || []).some(x => x.retryOf === m.id && x.status !== 'failed');

  const api = { estados, rotulos, selos, de, naAba, contar, selo, tique, frase, mostraFalha };
  if (typeof window !== 'undefined') window.SituacaoDaConversa = api;
  if (typeof module !== 'undefined') module.exports = api;
})();
