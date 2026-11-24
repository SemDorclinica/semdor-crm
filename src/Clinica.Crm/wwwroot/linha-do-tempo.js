// A LINHA DO TEMPO DA CONVERSA NO CRM WEB (24/11/2026, pedido do dono: "ordem cronológica certinha de cada mensagem,
// tanto mensagens, notas, bugs e afins"). A ordem vem PRONTA do servidor (conversation.timeline, OrdemDaConversa.cs):
// mensagens, notas e eventos pelo horário real do fato, com desempate estável. Aqui só se monta a lista na ordem dada e
// se corta a janela das mais recentes — nenhuma regra de ordem própria (uma segunda regra divergiria na primeira correção).
// CRM antigo sem timeline: mensagens e notas por hora, como era antes.
(function (raiz) {
  const PAGINA = 60;

  function itens(c) {
    const mensagens = c.messages || [], notas = (c.notes || []).map(n => ({...n, direction: 'note', status: 'note'}));
    const eventos = c.audit || [];
    if (!Array.isArray(c.timeline) || c.timeline.length === 0)
      return [...mensagens, ...notas].sort((a, b) => new Date(a.at) - new Date(b.at));
    const porId = new Map(mensagens.map(m => [m.id, m])), notaPorId = new Map(notas.map(n => [n.id, n]));
    const lista = [];
    for (const item of c.timeline) {
      if (item.kind === 'message' && porId.has(item.ref)) lista.push(porId.get(item.ref));
      else if (item.kind === 'note' && notaPorId.has(item.ref)) lista.push(notaPorId.get(item.ref));
      else if (item.kind === 'event' && eventos[Number(item.ref)]) {
        const e = eventos[Number(item.ref)];
        lista.push({id: 'evento-' + item.ref, direction: 'event', status: 'event', text: e.action, actor: e.actor, at: e.at});
      }
    }
    return lista;
  }

  // As `quantas` mais recentes (a conversa abre nas 60 e carrega as anteriores ao rolar para cima).
  function janela(lista, quantas) {
    const n = Math.max(PAGINA, quantas || PAGINA);
    return {visiveis: lista.slice(Math.max(0, lista.length - n)), anteriores: Math.max(0, lista.length - n)};
  }

  // Quantas mostrar para que a mensagem `id` (a citada) entre na janela.
  function quantasParaVer(lista, id, atual) {
    const i = lista.findIndex(m => m.id === id);
    if (i < 0) return atual;
    return Math.max(atual || PAGINA, lista.length - i);
  }

  // O que a prévia e o balão dizem de uma mídia sem texto: "Figurinha" ou "GIF" (a mesma palavra do servidor).
  function rotuloDaMidia(m) {
    if (m.sticker) return 'Figurinha';
    if (m.type === 'VIDEO' && m.animated) return 'GIF';
    return null;
  }

  const api = {PAGINA, itens, janela, quantasParaVer, rotuloDaMidia};
  if (typeof module !== 'undefined' && module.exports) module.exports = api;
  else raiz.LinhaDoTempo = api;
})(typeof window !== 'undefined' ? window : globalThis);
