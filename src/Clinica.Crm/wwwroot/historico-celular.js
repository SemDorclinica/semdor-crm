'use strict';
// O PROGRESSO DA IMPORTAÇÃO DO HISTÓRICO DO CELULAR (coexistência, nov/2026), em Configurações → Canais, onde já
// ficam as configurações do WhatsApp (uma porta por pergunta). Só a gestão vê: a rota responde 403 a quem não é
// supervisor nem administrador, e então o quadro fica escondido. Desligada a importação, o quadro some inteiro.
// Só contagens e datas: nenhum telefone, nome ou texto de mensagem passa por aqui.
const HistoricoCelular = (() => {
  const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  const num = n => Number(n || 0).toLocaleString('pt-BR');
  const data = d => d ? new Date(d).toLocaleString('pt-BR', { timeZone: 'America/Sao_Paulo', day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' }) : '—';

  function prazo(p) {
    if (!p.prazoAte) return 'O prazo de 24 h começa quando o cadastro incorporado for concluído.';
    if (p.historicoPedidoEm) return `Histórico pedido em ${data(p.historicoPedidoEm)} (prazo até ${data(p.prazoAte)}).`;
    return p.prazoVencido ? `O prazo terminou em ${data(p.prazoAte)}: a Meta só aceita o pedido nas 24 h depois do cadastro.`
      : `Faltam cerca de ${p.horasRestantes} h para pedir o histórico (até ${data(p.prazoAte)}).`;
  }

  /** O HTML do quadro a partir da resposta de /api/historico-celular (puro, para o teste). */
  function html(p) {
    if (!p || !p.ligado) return '';
    const tom = p.celularRecusou || p.erros > 0 || (p.prazoVencido && !p.historicoPedidoEm) ? 'amber' : p.completo ? 'green' : 'blue';
    const pct = p.progresso == null ? '' : ` · ${p.progresso}%`;
    const cartoes = [
      [p.nomeDaFase + pct, 'Fase da Meta', `${num(p.blocos)} blocos importados · ${num(p.blocosNaFila)} na fila`],
      [`${num(p.importadas)} de ${num(p.recebidas)}`, 'Mensagens importadas', `${num(p.conversasNovas)} conversas novas (encerradas) · ${num(p.midiasGuardadas)} mídias`],
      [num(p.puladas), 'Puladas', `${num(p.repetidas)} repetidas · ${num(p.daEquipe)} da equipe · ${num(p.semTelefone)} só com BSUID`],
      [num(p.erros), 'Erros', p.ultimaFalha ? esc(p.ultimaFalha) : 'Nenhum bloco recusado ou ilegível'],
    ];
    return `<div class="section-heading"><h2>Histórico do celular</h2><span class="pill ${tom}" role="status">${esc(p.situacao)}</span></div>`
      + `<p class="muted">${esc(prazo(p))} Cadastro concluído em ${data(p.cadastroConcluidoEm)} · atualizado em ${data(p.atualizadoEm)}.</p>`
      + `<div class="metrics">${cartoes.map(([v, t, s]) => `<article class="metric"><div class="metric-top">${esc(t)}</div><strong>${esc(v)}</strong><small>${s}</small></article>`).join('')}</div>`
      + `<p class="muted">As mensagens importadas aparecem nas conversas com a data original e o selo "importada do celular". Não geram aviso, sino nem resposta automática, e ficam fora do resumo do dia e das métricas de atendimento.</p>`;
  }

  let carregando = false;
  async function atualizar() {
    const alvo = document.getElementById('historicoCelular');
    if (!alvo || carregando) return;
    carregando = true;
    try {
      const r = await fetch('/api/historico-celular', { headers: { Accept: 'application/json' } });
      const p = r.ok ? await r.json() : null;
      const conteudo = html(p);
      alvo.innerHTML = conteudo;
      alvo.hidden = conteudo === '';
    } catch { alvo.hidden = true; }
    finally { carregando = false; }
  }

  function ligar() {
    document.addEventListener('click', e => { if (e.target.closest('[data-setting="connections"]')) setTimeout(atualizar, 0); });
    // Com a aba aberta, relê a cada 20 s (a importação corre em segundo plano); com ela fechada, não pergunta nada.
    setInterval(() => { if (document.getElementById('setting-connections')?.hidden === false) atualizar(); }, 20000);
  }

  if (typeof document !== 'undefined') document.addEventListener('DOMContentLoaded', ligar);
  return { html, atualizar };
})();
if (typeof module !== 'undefined') module.exports = HistoricoCelular;
