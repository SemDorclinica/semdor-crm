'use strict';
// MODO RECEPÇÃO (out/2026, fase 1 da unificação Recepção × CRM — docs/modo-recepcao.md): o CRM
// aberto DENTRO do app da Recepção, na aba "WhatsApp". Uma porta por pergunta: o que a Recepção
// já tem (Agenda, Meu dia, Relacionamento e os avisos de confirmação do sino) some daqui, e o
// resto do CRM fica igual. No celular e no navegador comum nada muda.
//
// A Recepção abre /?modo=recepcao#entrada=<bilhete>. O bilhete (uso único, 60 s) é trocado pela
// sessão em /api/login/ticket e sai da barra de endereço antes de qualquer outra coisa — não fica
// no histórico nem no Referer. As funções puras ficam exportadas para os testes em node.
(function (root, factory) {
  const api = factory();
  if (typeof module === 'object' && module.exports) module.exports = api; else root.SemDorModoRecepcao = api;
  if (typeof window !== 'undefined' && window.document && !(typeof module === 'object' && module.exports)) api.estado = api.iniciar(window);
})(typeof globalThis !== 'undefined' ? globalThis : this, function () {
  const CHAVE = 'semdor.modo';
  /** As páginas que a Recepção já tem: no modo Recepção elas não aparecem e quem pede uma vai às conversas. */
  const ocultas = ['clinic', 'today', 'relationship'];
  const recusa = 'Não foi possível entrar pela Recepção. Entre com seu usuário e senha.';

  function ativo(search, guardado) {
    return new URLSearchParams(search || '').get('modo') === 'recepcao' || guardado === 'recepcao';
  }
  function bilhete(hash) {
    const m = /(?:^#|&)entrada=([^&]+)/.exec(hash || '');
    return m ? decodeURIComponent(m[1]) : null;
  }
  function oculta(pagina, ligado) {
    return !!ligado && ocultas.includes(pagina);
  }
  function iniciar(win) {
    let guardado = null;
    try { guardado = win.sessionStorage.getItem(CHAVE); } catch { /* sem armazenamento: vale só a URL */ }
    const ligado = ativo(win.location.search, guardado);
    if (ligado) {
      try { win.sessionStorage.setItem(CHAVE, 'recepcao'); } catch { }
      win.document.documentElement.classList.add('modo-recepcao');
    }
    const b = bilhete(win.location.hash);
    if (b) win.history.replaceState(null, '', win.location.pathname + win.location.search);
    return { ligado, bilhete: b };
  }
  /** Troca o bilhete pela sessão. Devolve null quando entrou (ou não havia bilhete) e a frase para a tela quando não. */
  async function entrar(estado, fetchFn) {
    if (!estado?.bilhete) return null;
    const bilheteUsado = estado.bilhete; estado.bilhete = null; // uso único também aqui: nunca reenviar
    try {
      const s = await (await fetchFn('/api/session', { credentials: 'same-origin' })).json();
      const r = await fetchFn('/api/login/ticket', {
        method: 'POST', credentials: 'same-origin',
        headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': s.csrf },
        body: JSON.stringify({ ticket: bilheteUsado })
      });
      if (r.ok) return null;
      const e = await r.json().catch(() => null);
      return e?.error || recusa;
    } catch { return recusa; }
  }
  return { ocultas, ativo, bilhete, oculta, iniciar, entrar, recusa };
});
