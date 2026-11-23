'use strict';
// Cadastro incorporado PRÓPRIO, em coexistência (EmbeddedSignup.cs). O SDK da Meta só carrega pela rota
// /coexistencia, que tem CSP própria; aberto como arquivo estático, o botão avisa e não faz nada.
(function () {
  const $ = (id) => document.getElementById(id);
  let csrf = '';
  let sessao = null; // { code, waba_id, phone_number_id }

  function avisar(texto, tom) { const a = $('aviso'); a.textContent = texto; a.dataset.tom = tom || ''; a.hidden = !texto; }

  async function api(caminho, corpo) {
    const r = await fetch('/api/' + caminho, corpo === undefined ? {} : { method: 'POST', headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrf }, body: JSON.stringify(corpo) });
    let dados = null; try { dados = await r.json(); } catch { dados = null; }
    if (!r.ok) throw new Error(r.status === 401 ? 'Entre no CRM nesta mesma janela e volte a esta página.' : (dados && dados.error) || 'Não foi possível concluir.');
    return dados;
  }

  function linha(dl, rotulo, valor) { const dt = document.createElement('dt'); dt.textContent = rotulo; const dd = document.createElement('dd'); dd.textContent = valor; dl.append(dt, dd); }

  function mostrar(estado) {
    $('antes').hidden = !!estado.numeroOficial; $('feito').hidden = !estado.numeroOficial;
    $('campos').textContent = (estado.camposDoWebhook || []).join(', ');
    if (!estado.ligado) { avisar(estado.pendencia || 'Cadastro incorporado desligado nesta instalação (META_ES_APP_ID e META_ES_CONFIG_ID).', 'erro'); return; }
    const n = estado.numeroOficial;
    if (!n) { carregarSdk(estado); return; }
    const dl = $('dados'); dl.textContent = '';
    linha(dl, 'Número', n.numero || '(não informado)');
    linha(dl, 'Conta (WABA)', n.wabaId);
    linha(dl, 'Coexistência', n.emCoexistencia ? 'confirmada (app e CRM)' : 'NÃO confirmada pela Meta: ' + (n.plataformaInformada || 'sem plataforma'));
    linha(dl, 'Conectado em', new Date(n.concluidoEm).toLocaleString('pt-BR'));
    linha(dl, 'Variáveis da troca', 'META_WA_PHONE_NUMBER_ID=' + n.variaveis.META_WA_PHONE_NUMBER_ID + ' · META_WA_SENDER=' + n.variaveis.META_WA_SENDER + ' · META_WA_WABA_ID=' + n.variaveis.META_WA_WABA_ID);
    const pedido = n.historicoPedidoEm ? 'Histórico pedido em ' + new Date(n.historicoPedidoEm).toLocaleString('pt-BR') + '. Ele chega aos poucos pelo webhook.' : null;
    $('prazo').textContent = pedido || ('Prazo da Meta: até ' + new Date(n.sincronizarAte).toLocaleString('pt-BR') + '. Uma vez só: depois, só desligando a coexistência no celular e refazendo o cadastro.');
    $('sincronizar').disabled = !!n.historicoPedidoEm || Date.now() > Date.parse(n.sincronizarAte);
  }

  function carregarSdk(estado) {
    window.fbAsyncInit = function () {
      try { FB.init({ appId: estado.appId, autoLogAppEvents: true, xfbml: false, version: estado.versaoGraph }); $('comecar').disabled = false; }
      catch { avisar('A janela da Meta não abriu. Abra esta página pelo endereço /coexistencia do CRM.', 'erro'); }
    };
    // Os dados da sessão (conta e número) chegam por mensagem da janela da Meta; o code, pela resposta do login.
    window.addEventListener('message', (e) => {
      if (!/^https:\/\/([a-z0-9-]+\.)?facebook\.com$/.test(e.origin)) return;
      let d; try { d = typeof e.data === 'string' ? JSON.parse(e.data) : e.data; } catch { return; }
      if (!d || d.type !== 'WA_EMBEDDED_SIGNUP') return;
      if (d.event === 'CANCEL') { avisar('Cadastro interrompido na janela da Meta' + (d.data && d.data.current_step ? ' (etapa ' + d.data.current_step + ')' : '') + '. Nada foi alterado.', 'erro'); return; }
      if (d.data && d.data.waba_id) { sessao = Object.assign(sessao || {}, { waba_id: d.data.waba_id, phone_number_id: d.data.phone_number_id }); concluirSePronto(); }
    });
    const s = document.createElement('script'); s.src = 'https://connect.facebook.net/pt_BR/sdk.js'; s.async = true; s.crossOrigin = 'anonymous';
    s.onerror = () => avisar('Não carregou o SDK da Meta. Confira a internet e abra pelo endereço /coexistencia.', 'erro');
    document.body.append(s);
    $('comecar').onclick = () => {
      avisar('Siga na janela da Meta e confirme no celular.', '');
      FB.login((r) => {
        if (r.authResponse && r.authResponse.code) { sessao = Object.assign(sessao || {}, { code: r.authResponse.code }); concluirSePronto(); }
        else avisar('A janela foi fechada antes do fim. Nada foi alterado.', 'erro');
      }, { config_id: estado.configId, response_type: 'code', override_default_response_type: true,
           extras: { setup: {}, featureType: 'whatsapp_business_app_onboarding', sessionInfoVersion: '3' } });
    };
  }

  let concluindo = false;
  async function concluirSePronto() {
    if (concluindo || !sessao || !sessao.code || !sessao.waba_id) return;
    concluindo = true; $('comecar').disabled = true; avisar('Ligando o número ao CRM…', '');
    try {
      await api('coexistencia/concluir', { code: sessao.code, wabaId: sessao.waba_id, phoneNumberId: sessao.phone_number_id });
      avisar('Número oficial ligado ao CRM. Agora peça os contatos e o histórico (prazo de 24 horas).', 'ok');
      mostrar(await api('coexistencia/estado'));
    } catch (e) { avisar(e.message, 'erro'); $('comecar').disabled = false; concluindo = false; sessao = null; }
  }

  function tabela(relatorio) {
    const t = $('modelos'); const corpo = t.querySelector('tbody'); corpo.textContent = '';
    for (const m of relatorio.modelos) {
      const tr = document.createElement('tr');
      for (const v of [m.nome, m.idioma, m.situacao, m.motivo || '']) { const td = document.createElement('td'); td.textContent = v; tr.append(td); }
      corpo.append(tr);
    }
    t.hidden = false;
    avisar((relatorio.simulado ? 'Simulação: ' + relatorio.migrados + ' vão migrar' : relatorio.migrados + ' migrados') + ', ' + relatorio.falharam + ' com falha, ' + relatorio.ignorados + ' fora (detalhes na tabela).', relatorio.falharam ? 'erro' : 'ok');
  }

  async function iniciar() {
    try {
      const s = await (await fetch('/api/session')).json(); csrf = s.csrf;
      const estado = await api('coexistencia/estado'); mostrar(estado);
      $('sincronizar').onclick = async () => { $('sincronizar').disabled = true; try { await api('coexistencia/sincronizar', {}); avisar('Contatos e histórico pedidos à Meta. Eles chegam aos poucos.', 'ok'); mostrar(await api('coexistencia/estado')); } catch (e) { avisar(e.message, 'erro'); $('sincronizar').disabled = false; } };
      $('simular').onclick = async () => { try { tabela(await api('coexistencia/modelos', { simular: true })); $('migrar').disabled = false; } catch (e) { avisar(e.message, 'erro'); } };
      $('migrar').onclick = async () => { if (!confirm('Migrar os modelos aprovados para a conta do número oficial?')) return; $('migrar').disabled = true; try { tabela(await api('coexistencia/modelos', { simular: false })); } catch (e) { avisar(e.message, 'erro'); $('migrar').disabled = false; } };
    } catch (e) { avisar(e.message, 'erro'); }
  }
  iniciar();
})();
