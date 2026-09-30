'use strict';
((root) => {
  function parse(hash, pages, sections, currentSection = 'automation') {
    const parts = String(hash || '').replace(/^#/, '').split('/');
    let page = Object.hasOwn(pages, parts[0]) ? parts[0] : 'inbox';
    let section = currentSection;
    if (page !== 'recall' && Object.hasOwn(sections, page)) { section = page; page = 'settings'; }
    if (page === 'settings' && Object.hasOwn(sections, parts[1])) section = parts[1];
    let conversationId = null;
    if (page === 'inbox' && parts[1]) {
      try { conversationId = decodeURIComponent(parts[1]); } catch { conversationId = null; }
    }
    return {page, section, conversationId};
  }
  function hash({page, section, conversationId}) {
    return '#' + page + (page === 'settings' ? '/' + section : page === 'inbox' && conversationId ? '/' + encodeURIComponent(conversationId) : '');
  }
  // One reader at a time. A newer destination invalidates an older fetch, and
  // a busy send defers navigation without dropping the user's latest request.
  function createQueue({apply, ready = () => true, error = () => {}}) {
    let generation = 0, pending = null, active = null, task = null;
    function cancel() {
      pending = null;
      const token = ++generation;
      return () => token === generation;
    }
    function request(value) {
      if (pending?.value === value || active?.value === value && active.token === generation) return task;
      pending = {value, token: ++generation};
      return flush();
    }
    function flush() {
      if (task || !pending || !ready()) return task;
      task = (async () => {
        while (pending && ready()) {
          active = pending; pending = null;
          const item = active, current = () => item.token === generation;
          try { await apply(item.value, current); } catch (e) { if (current()) error(e); }
          active = null;
        }
      })().finally(() => { task = null; if (pending && ready()) flush(); });
      return task;
    }
    return {request, flush, cancel};
  }
  const api = {parse, hash, createQueue};
  if (typeof module === 'object' && module.exports) module.exports = api;
  else root.WorkspaceNavigation = Object.freeze(api);
})(typeof globalThis === 'object' ? globalThis : this);
