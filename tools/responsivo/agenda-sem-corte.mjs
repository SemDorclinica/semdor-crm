// Teste de corte da agenda na conversa (26/11/2026, paridade com o calendário do Clinica #408).
// Monta o calendário, os campos e os horários com o HTML de verdade (agenda-na-conversa.js) e o CSS de verdade
// (as folhas na ordem do index.html) e reprova se algo sai da caixa, se a grade não tem 6 × 7 células iguais,
// se a altura muda de um mês para outro ou se a página rola para o lado — em 360, 390 e 430 (folha de tela cheia)
// e em 1366 (painel de 380 px). Só dados fictícios. Uso: node tools/responsivo/agenda-sem-corte.mjs
import { chromium } from 'playwright';
import { readFileSync, existsSync } from 'node:fs';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';
import path from 'node:path';

const raiz = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '../..');
const www = path.join(raiz, 'src/Clinica.Crm/wwwroot');
const A = createRequire(import.meta.url)(path.join(www, 'agenda-na-conversa.js'));
const folhas = [...readFileSync(path.join(www, 'index.html'), 'utf8').matchAll(/<link rel="stylesheet" href="\/([^"?]+)/g)].map(m => m[1]);
if (!folhas.includes('agenda-na-conversa.css')) throw new Error('index.html não carrega agenda-na-conversa.css');

const hoje = '2026-11-26';
const iso = (d, h) => `${d}T${h}:00-03:00`;
// Nomes compridos de propósito: o botão mostra o nome curto (o title mostra inteiro) e nada corta.
const vagas = ['08:00', '08:30', '09:15', '10:00', '11:45', '14:00', '15:30', '16:15', '17:00', '18:30']
  .map((h, i) => ({ inicio: iso('2026-11-27', h), profissional: i % 2 ? 'Dra. Maria Auxiliadora Fictícia' : 'Dr. Exemplo' }));
const filtros = A.htmlFiltros({
  opcoes: [{ chave: 'a', rotulo: 'Acupuntura' }, { chave: 'c', rotulo: 'Consulta médica' }], opcaoChave: 'c',
  profissionais: [{ id: 1, name: 'Dra. Maria Auxiliadora Fictícia' }, { id: 2, name: 'Dr. Exemplo' }], profissionalId: '',
  convenio: 'Convênio Exemplo Saúde', rotulo: 'Consulta médica', duracao: 30 });
const tela = mes => `<div class="ag"><section class="ag-sec">${filtros}</section>`
  + A.htmlCalendario({ mes, hoje, diasComVaga: new Set(['2026-11-27', '2026-11-30', '2026-12-02', '2027-02-03']), dia: '2026-11-27', carregando: false })
  + A.htmlSlots({ dia: '2026-11-27', vagas: A.doDia(vagas, '2026-11-27', true), profissionalFixo: false }) + '</div>';
const pagina = mes => `<!doctype html><html lang="pt-BR"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">`
  + folhas.map(f => `<link rel="stylesheet" href="/${f}">`).join('') + `</head><body><main id="page-inbox" class="page"><aside class="contact-panel ag-larga is-open">`
  + `<div class="side-pane" data-side-pane="agenda">${tela(mes)}</div></aside></main></body></html>`;

const larguras = [{ w: 360, h: 760 }, { w: 390, h: 844 }, { w: 430, h: 932 }, { w: 1366, h: 768 }];
const meses = ['2026-11-01', '2027-02-01', '2027-05-01']; // começa no domingo, fevereiro curto, o último do seletor
const falhas = [];
const browser = await chromium.launch(process.env.CHROMIUM_PATH ? { executablePath: process.env.CHROMIUM_PATH } : {});
try {
  for (const { w, h } of larguras) {
    const page = await browser.newPage({ viewport: { width: w, height: h } });
    await page.route('http://crm.teste/**', async rota => {
      const url = new URL(rota.request().url());
      if (url.pathname === '/') return rota.fulfill({ contentType: 'text/html', body: pagina(url.searchParams.get('mes')) });
      const arq = path.join(www, decodeURIComponent(url.pathname));
      return existsSync(arq) && arq.startsWith(www) ? rota.fulfill({ path: arq }) : rota.fulfill({ status: 404, body: '' });
    });
    const alturas = [];
    for (const mes of meses) {
      await page.goto(`http://crm.teste/?mes=${mes}`);
      await page.evaluate(() => document.fonts.ready);
      const r = await page.evaluate(() => {
        const erros = [], box = e => e.getBoundingClientRect();
        const ag = document.querySelector('.ag'), caixa = box(ag);
        if (caixa.width < 300) erros.push(`a agenda ficou com ${caixa.width.toFixed(0)} px`);
        if (document.scrollingElement.scrollWidth > innerWidth + 1) erros.push(`a página rola para o lado (${document.scrollingElement.scrollWidth} > ${innerWidth})`);
        for (const e of ag.querySelectorAll('*')) {
          const b = box(e);
          if (!b.width && !b.height) continue;
          if (b.left < caixa.left - 0.5 || b.right > caixa.right + 0.5) erros.push(`${e.tagName.toLowerCase()}.${e.className} sai da caixa (${b.left.toFixed(1)}–${b.right.toFixed(1)} fora de ${caixa.left.toFixed(1)}–${caixa.right.toFixed(1)})`);
        }
        // Texto que não pode cortar: rótulos, mês, Hoje, horas, dia do número, título do dia.
        const canvas = document.createElement('canvas').getContext('2d');
        const larguraTexto = (e, t) => { const s = getComputedStyle(e); canvas.font = `${s.fontWeight} ${s.fontSize} ${s.fontFamily}`; return canvas.measureText(t).width; };
        for (const sel of ag.querySelectorAll('select')) {
          const s = getComputedStyle(sel), livre = sel.clientWidth - parseFloat(s.paddingLeft) - parseFloat(s.paddingRight);
          const t = sel.options[sel.selectedIndex].text, precisa = larguraTexto(sel, t);
          if (precisa > livre + 0.5) erros.push(`o campo "${sel.dataset.agCampo}" corta "${t}" (${precisa.toFixed(0)} > ${livre.toFixed(0)} px)`);
        }
        // Nada corta com reticências nem rola por dentro (como a medirAgenda do Clinica #408): o nome do profissional no
        // botão de horário vai curto ("Dra. Maria"), inteiro só no title.
        for (const e of ag.querySelectorAll('.ag-cal, .ag-grade, .ag-dia, .ag-slot, .ag-slot small, .ag-vaga'))
          if (e.getBoundingClientRect().width > 0 && e.scrollWidth > e.clientWidth + 1) erros.push(`"${e.textContent.trim().slice(0, 30)}" cortado em ${e.tagName.toLowerCase()}.${e.className} (+${e.scrollWidth - e.clientWidth} px)`);
        for (const e of ag.querySelectorAll('.ag-filtros label, .ag-hoje-btn, .ag-sec h3, .ag-num'))
          if (e.scrollWidth > e.clientWidth + 1 || e.scrollHeight > e.clientHeight + 1) erros.push(`"${e.textContent.trim().slice(0, 30)}" cortado`);
        for (const s of ag.querySelectorAll('.ag-slot')) {
          const hora = s.firstChild.textContent, precisa = larguraTexto(s, hora), cs = getComputedStyle(s);
          if (precisa > s.clientWidth - parseFloat(cs.paddingLeft) - parseFloat(cs.paddingRight) + 0.5) erros.push(`a hora ${hora} cortada`);
        }
        // A linha do mês (‹ Novembro 2026 ⌄ › Hoje) é uma linha só: tudo no mesmo centro vertical.
        const meio = e => { const b = box(e); return (b.top + b.bottom) / 2; }, seta = meio(ag.querySelector('.ag-cal-topo .ag-icone'));
        for (const e of ag.querySelectorAll('.ag-mes select, .ag-mes svg, .ag-hoje-btn, .ag-cal-topo .ag-icone'))
          if (Math.abs(meio(e) - seta) > 2) erros.push(`${e.tagName.toLowerCase()} da linha do mês desalinhado das setas (${(meio(e) - seta).toFixed(1)} px)`);
        const dias = [...ag.querySelectorAll('.ag-dia')].map(box);
        if (dias.length !== 42) erros.push(`a grade tem ${dias.length} dias, não 42`);
        const ws = dias.map(d => d.width), hs = dias.map(d => d.height);
        if (Math.max(...ws) - Math.min(...ws) > 1) erros.push(`células de larguras diferentes (${Math.min(...ws).toFixed(1)}–${Math.max(...ws).toFixed(1)})`);
        if (Math.max(...hs) - Math.min(...hs) > 0.5) erros.push('células de alturas diferentes');
        if (Math.min(...ws) < 40) erros.push(`célula estreita demais para o toque (${Math.min(...ws).toFixed(1)} px)`);
        if (new Set(dias.map(d => Math.round(d.top))).size !== 6) erros.push('a grade não tem 6 linhas');
        const sem = [...ag.querySelectorAll('.ag-sem')].map(box);
        sem.forEach((s, i) => { if (Math.abs((s.left + s.right) / 2 - (dias[i].left + dias[i].right) / 2) > 1) erros.push(`o cabeçalho ${i + 1} desalinhado da coluna`); });
        for (const n of ag.querySelectorAll('.ag-num')) { const b = box(n); if (Math.abs(b.width - b.height) > 0.5) erros.push('o número não está num círculo'); }
        return { erros, altura: box(ag.querySelector('.ag-cal')).height };
      });
      alturas.push(r.altura);
      for (const e of r.erros) falhas.push(`${w}px ${mes}: ${e}`);
    }
    if (Math.max(...alturas) - Math.min(...alturas) > 0.5) falhas.push(`${w}px: a altura do calendário muda de um mês para outro (${alturas.map(a => a.toFixed(1)).join(', ')})`);
    console.log(`${w}px: calendário ${alturas[0].toFixed(0)} px de altura em ${meses.length} meses`);
    await page.close();
  }
} finally { await browser.close(); }
if (falhas.length) { console.error('Corte na agenda da conversa:\n- ' + [...new Set(falhas)].join('\n- ')); process.exit(1); }
console.log('Agenda da conversa sem corte em 360, 390, 430 e 1366.');
