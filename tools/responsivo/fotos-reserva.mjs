// Fotos da reserva de horário sem ficha (nov/2026) para o QA de design: a TELA INTEIRA do CRM (o index.html de verdade,
// sem os scripts, com o CSS de verdade), a conversa e o painel Agenda aberto com o HTML de agenda-na-conversa.js e o
// rodapé preso embaixo. 1024 e 1366 mostram o painel ao lado da conversa; 390, a folha de tela cheia.
// E REPROVA (roda no CI) se o rodapé de decisão sair da tela, o painel passar da largura ou o botão do celular tiver menos de 44 px: o botão principal tem de estar
// sempre ao alcance (QA nov/2026 — em 1024 o painel por cima crescia além da janela e o "Reservar" sumia).
// Só dados fictícios. Uso: node tools/responsivo/fotos-reserva.mjs  (FOTOS=pasta guarda as fotos)
import { chromium } from 'playwright';
import { readFileSync, existsSync, mkdirSync } from 'node:fs';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';
import path from 'node:path';

const raiz = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '../..');
const www = path.join(raiz, 'src/Clinica.Crm/wwwroot');
const A = createRequire(import.meta.url)(path.join(www, 'agenda-na-conversa.js'));
const fotos = process.env.FOTOS;
if (fotos) mkdirSync(fotos, { recursive: true });
const falhas = [];
const indice = readFileSync(path.join(www, 'index.html'), 'utf8').replace(/<script\b[^>]*>[\s\S]*?<\/script>/g, '');

const ficha = '<section class="ag-sec"><h3>Paciente</h3><div class="ag-cartao ag-ficha"><div><b>Fernanda Lopes</b> <span class="ag-selo ag-neu">Sem ficha</span><small>Nenhuma ficha com este número. Dá para reservar só com o nome; o cadastro fica para o balcão.</small></div></div></section>';
const telas = {
  lista: { corpo: ficha + A.htmlReservas({ podeMexer: true, reservas: [
    { id: 1, quando: 'sex 27/11 · 14:00', linha: 'Acupuntura · Dra. Helena · Particular', lembrete: 'confirmed' },
    { id: 2, quando: 'seg 30/11 · 09:30', linha: 'Consulta médica · Dr. Exemplo · Saúde Petrobras', lembrete: 'cancel-requested' }] }) },
  reservar: { corpo: ficha + A.htmlReservar({ quando: 'sex 27/11 · 14:00', de: null, profissional: 'Dra. Helena Duarte', oque: 'Acupuntura',
    nome: 'Fernanda Lopes', via: 'Convênio', convenio: 'Unimed', aviso: '' }), pe: A.htmlRodapeReservar({ remarcando: false, enviando: false }) },
  remarcar: { corpo: ficha + A.htmlReservar({ quando: 'seg 30/11 · 09:30', de: 'sex 27/11 14:00', profissional: 'Dra. Helena Duarte', oque: 'Acupuntura',
    nome: '', via: 'Particular', convenio: '', aviso: '' }), pe: A.htmlRodapeReservar({ remarcando: true, enviando: false }) },
  desmarcar: { corpo: ficha + A.htmlDesmarcarReserva({ quando: 'sex 27/11 · 14:00', linha: 'Acupuntura · Dra. Helena Duarte', motivo: 'A pessoa pediu', aviso: '' }),
    pe: A.htmlRodapeDesmarcarReserva({ motivo: 'A pessoa pediu', enviando: false }) }
};

const browser = await chromium.launch(process.env.CHROMIUM_PATH ? { executablePath: process.env.CHROMIUM_PATH } : {});
try {
  for (const { w, h } of [{ w: 390, h: 844 }, { w: 1024, h: 768 }, { w: 1366, h: 768 }]) {
    const page = await browser.newPage({ viewport: { width: w, height: h } });
    await page.route('http://crm.teste/**', rota => {
      const url = new URL(rota.request().url());
      if (url.pathname === '/') return rota.fulfill({ contentType: 'text/html', body: indice });
      const arq = path.join(www, decodeURIComponent(url.pathname));
      return existsSync(arq) && arq.startsWith(www) ? rota.fulfill({ path: arq }) : rota.fulfill({ status: 404, body: '' });
    });
    for (const [nome, t] of Object.entries(telas)) {
      await page.goto('http://crm.teste/');
      await page.evaluate(({ corpo, pe }) => {
        const $ = id => document.getElementById(id), mostra = e => { if (e) e.hidden = false; };
        mostra($('workspace')); mostra($('navigation')); mostra($('detailView'));
        $('conversationEmpty')?.setAttribute('hidden', '');
        document.querySelector('[data-page="inbox"]')?.classList.add('active');
        document.querySelectorAll('.page').forEach(p => p.classList.toggle('active', p.id === 'page-inbox'));
        $('contactName').textContent = 'Fernanda Lopes'; $('contactMeta').textContent = '(22) 99812-3344 · WhatsApp';
        $('rows').innerHTML = '<button class="conversation-row selected"><strong>Fernanda Lopes</strong><span>Pode ser à tarde 🙂</span></button>';
        $('messages').innerHTML = '<div class="message incoming"><p>Oi! Vi o anúncio. Tem horário para acupuntura esta semana?</p></div><div class="message outgoing"><p>Olá, Fernanda! Tenho sexta às 14h. Pode ser?</p></div><div class="message incoming"><p>Pode ser à tarde 🙂</p></div>';
        // Como o abrir() da aba: o painel só abre POR CIMA (is-open) quando a largura o esconde (≤ 1279 px).
        const painel = $('contactPanel'); mostra(painel); painel.classList.add('ag-larga');
        if (getComputedStyle(painel).display === 'none') painel.classList.add('is-open');
        document.querySelectorAll('[data-side-pane]').forEach(p => { p.hidden = p.dataset.sidePane !== 'agenda'; });
        document.querySelectorAll('[data-side-tab]').forEach(b => b.setAttribute('aria-selected', String(b.dataset.sideTab === 'agenda')));
        const pane = document.querySelector('[data-side-pane="agenda"]');
        pane.insertAdjacentHTML('afterbegin', `<div id="agendaConversa" class="ag">${corpo}</div>` + (pe ? `<div id="agendaConversaPe" class="ag-pe">${pe}</div>` : ''));
        if (pe) pane.classList.add('ag-decidindo');
      }, t);
      await page.evaluate(() => document.fonts.ready);
      const r = await page.evaluate(() => { const pe = document.getElementById('agendaConversaPe');
        // Só o painel conta: a conversa ATRÁS da folha (390) é desenhada pelo app.js, que esta foto não roda.
        const painel = document.getElementById('contactPanel');
        const largos = [...painel.querySelectorAll('*')].filter(e => e.getClientRects().length && e.getBoundingClientRect().right > innerWidth + 1)
          .slice(0, 3).map(e => e.tagName.toLowerCase() + '.' + String(e.className).slice(0, 40));
        return { largos, pe: pe && pe.getBoundingClientRect().toJSON(), botoes: pe ? [...pe.querySelectorAll('button')].map(b => b.getBoundingClientRect().height) : [] }; });
      if (r.pe && (r.pe.bottom > h + 1 || r.pe.top < 0)) falhas.push(`${w}px ${nome}: o rodapé com os botões sai da tela (${Math.round(r.pe.top)}–${Math.round(r.pe.bottom)} de ${h})`);
      if (r.largos.length) falhas.push(`${w}px ${nome}: o painel passa da tela (${r.largos.join(' | ')})`);
      if (w <= 760 && r.botoes.some(a => a < 43.5)) falhas.push(`${w}px ${nome}: botão do rodapé abaixo de 44 px`);
      if (fotos) await page.screenshot({ path: path.join(fotos, `${String(w).padStart(4, '0')}-reserva-${nome}.png`) });
    }
    await page.close();
  }
} finally { await browser.close(); }
if (falhas.length) { console.error('Rodapé da reserva fora do alcance:\n- ' + falhas.join('\n- ')); process.exit(1); }
console.log('Telas da reserva: rodapé ao alcance em 390, 1024 e 1366' + (fotos ? '; fotos em ' + fotos : '.'));
