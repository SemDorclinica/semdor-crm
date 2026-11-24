'use strict';
// "Outro dia" em dd/mm/aaaa (nov/2026): o campo type=date desenha a data no idioma do NAVEGADOR (11/25/2026 num
// navegador em inglês). A pessoa digita e lê em dd/mm/aaaa no campo de texto; o #clinicDate (ISO, aaaa-mm-dd) continua
// sendo a fonte do filtro e abre o calendário nativo por cima do ícone. app.js chama DataBr.sync() a cada renderClinic.
(() => {
  const iso = () => document.getElementById('clinicDate');
  const br = () => document.getElementById('clinicDateBr');
  const paraBr = v => /^\d{4}-\d{2}-\d{2}$/.test(v || '') ? v.slice(8, 10) + '/' + v.slice(5, 7) + '/' + v.slice(0, 4) : '';
  const paraIso = t => {
    const m = /^(\d{2})\/(\d{2})\/(\d{4})$/.exec(t || '');
    if (!m) return null;
    const d = new Date(Date.UTC(+m[3], +m[2] - 1, +m[1]));
    return d.getUTCFullYear() === +m[3] && d.getUTCMonth() === +m[2] - 1 && d.getUTCDate() === +m[1] ? `${m[3]}-${m[2]}-${m[1]}` : null;
  };
  const mascara = t => {
    const n = (t || '').replace(/\D/g, '').slice(0, 8);
    return n.length > 4 ? `${n.slice(0, 2)}/${n.slice(2, 4)}/${n.slice(4)}` : n.length > 2 ? `${n.slice(0, 2)}/${n.slice(2)}` : n;
  };
  const sync = () => {
    const b = br(), i = iso();
    if (!b || !i || document.activeElement === b) return;
    b.value = paraBr(i.value);
    b.removeAttribute('aria-invalid');
  };
  if (typeof document !== 'undefined') document.addEventListener('DOMContentLoaded', () => {
    const b = br(), i = iso();
    if (!b || !i) return;
    b.addEventListener('input', () => {
      b.value = mascara(b.value);
      const v = b.value === '' ? '' : paraIso(b.value);
      const completa = b.value.length === 10;
      b.toggleAttribute('aria-invalid', completa && v === null);
      if (v === null || v === i.value) return;
      i.value = v;
      i.dispatchEvent(new Event('input', { bubbles: true }));
    });
    b.addEventListener('blur', sync);
    i.addEventListener('change', sync);
    i.addEventListener('click', () => { try { i.showPicker(); } catch { /* navegador sem showPicker: o clique nativo abre */ } });
  });
  const api = { sync, paraBr, paraIso, mascara };
  if (typeof window !== 'undefined') window.DataBr = api;
  if (typeof module !== 'undefined') module.exports = api;
})();
