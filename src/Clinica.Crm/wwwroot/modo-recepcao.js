'use strict';
// MODO RECEPÇÃO (out/2026, fase 1 da unificação Recepção × CRM — docs/modo-recepcao.md): o CRM
// aberto DENTRO do app da Recepção, na aba "WhatsApp". Uma porta por pergunta: o que a Recepção
// já tem (Agenda, Meu dia, Relacionamento e os avisos de confirmação do sino) some daqui, e o
// resto do CRM fica igual. No celular e no navegador comum nada muda.
//
// A Recepção abre /?modo=recepcao#entrada=<bilhete>. O bilhete (uso único, 60 s) é trocado pela
// sessão em /api/login/ticket e sai da barra de endereço antes de qualquer outra coisa — não fica
// no histórico nem no Referer. As funções puras ficam exportadas para os testes em node.
//
// Fase 2 (out/2026): "Escrever no WhatsApp" do Acompanhamento, da Confirmação e da ficha leva à aba
// WhatsApp com #entrada=…&abrir=<pedido>: o CRM abre (ou começa) a conversa daquele paciente, liga a
// ficha que a recepção escolheu no Clinica e deixa a mensagem pronta para ela revisar e enviar. O
// pedido chega também com a página já aberta (a aba só troca o fragmento: evento hashchange).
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
  /** O pedido de conversa do fragmento: { telefone, nome, paciente, texto } — ou null. */
  function pedido(hash) {
    const m = /(?:^#|&)abrir=([^&]+)/.exec(hash || '');
    if (!m) return null;
    try {
      const p = JSON.parse(decodeURIComponent(m[1]));
      const telefone = String(p?.telefone ?? '').replace(/\D/g, '');
      if (telefone.length < 10 || telefone.length > 13) return null;
      return {
        telefone, nome: String(p.nome ?? '').trim().slice(0, 120) || 'Paciente',
        paciente: Number.isInteger(p.paciente) && p.paciente > 0 ? p.paciente : null,
        texto: String(p.texto ?? '').slice(0, 4096)
      };
    } catch { return null; }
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
    const b = bilhete(win.location.hash), p = pedido(win.location.hash);
    if (b || p) win.history.replaceState(null, '', win.location.pathname + win.location.search);
    const estado = { ligado, bilhete: b, pedido: p, aoPedir: null };
    // Com a página aberta, a aba da Recepção só troca o fragmento. Este ouvinte nasce antes do
    // roteador do app.js e para o evento: "#entrada=…" não é rota de tela.
    win.addEventListener('hashchange', e => {
      const nb = bilhete(win.location.hash), np = pedido(win.location.hash);
      if (!nb && !np) return;
      e.stopImmediatePropagation();
      win.history.replaceState(null, '', win.location.pathname + win.location.search);
      estado.bilhete = nb || null; estado.pedido = np;
      if (estado.aoPedir) estado.aoPedir();
    });
    return estado;
  }
  /**
   * Liga o modo ao app, depois do primeiro boot. A cada chegada (bilhete novo e/ou pedido):
   * entra com o bilhete e chama fn({ pedido, aviso, entrou }) uma vez só. "entrou" = a sessão foi
   * trocada agora, e o app precisa reler a dele (o CSRF muda com ela) antes de escrever.
   */
  function ligar(estado, fetchFn, fn) {
    if (!estado) return;
    estado.aoPedir = async () => {
      const entrou = !!estado.bilhete;
      const aviso = await entrar(estado, fetchFn);
      const p = estado.pedido; estado.pedido = null;
      if (p || entrou) await fn({ pedido: p, aviso, entrou });
    };
    if (estado.pedido) estado.aoPedir();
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
  return { ocultas, ativo, bilhete, pedido, oculta, iniciar, entrar, ligar, recusa };
});
