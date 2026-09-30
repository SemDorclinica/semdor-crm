'use strict';
((root) => {
  function format(Recorder) {
    if (typeof Recorder?.isTypeSupported !== 'function') return null;
    for (const [mimeType, extension] of [['audio/webm;codecs=opus', 'webm'], ['audio/ogg;codecs=opus', 'ogg'], ['audio/mp4', 'm4a']]) {
      if (Recorder.isTypeSupported(mimeType)) return {mimeType, extension};
    }
    return null;
  }
  function createRecorder({mediaDevices, Recorder, canKeep, onOpen, onClose, onTime, onSaved, onError,
    now = () => Date.now(), setTimer = setInterval, clearTimer = clearInterval}) {
    let active = null;
    function dispose(job) {
      if (job.timer) clearTimer(job.timer);
      job.stream?.getTracks().forEach(track => track.stop());
      if (active === job) { active = null; if (job.opened) onClose(); }
    }
    async function finish(job) {
      if (job.finished) return;
      job.finished = true;
      const keep = !job.discard && canKeep(job.context);
      dispose(job);
      if (!keep) return;
      try {
        const blob = new Blob(job.chunks, {type: job.recorder.mimeType || job.format.mimeType});
        if (!blob.size) throw Error('A gravação ficou vazia. Grave novamente.');
        await onSaved(blob, job.format.extension, job.context);
      } catch (error) { if (canKeep(job.context)) onError(error.message || 'Não foi possível preparar o áudio.'); }
    }
    function stop(discard = false) {
      const job = active; if (!job) return;
      job.discard ||= discard;
      if (job.recorder) {
        if (job.stopping) return;
        job.stopping = true;
        if (job.recorder.state !== 'inactive') try { job.recorder.stop(); } catch { finish(job); }
      } else { job.finished = true; dispose(job); }
    }
    async function start(context) {
      if (active || !canKeep(context)) return false;
      const chosen = format(Recorder);
      if (!chosen) { onError('Este navegador não oferece um formato de gravação compatível. Você pode anexar um áudio.'); return false; }
      const job = {context, format: chosen, chunks: [], bytes: 0, discard: false, finished: false, opened: false};
      active = job;
      try {
        job.stream = await mediaDevices.getUserMedia({audio: true});
        if (active !== job || job.finished || !canKeep(context)) { dispose(job); return false; }
        job.recorder = new Recorder(job.stream, {mimeType: chosen.mimeType});
        job.recorder.ondataavailable = event => {
          if (!job.discard && event.data?.size) { job.chunks.push(event.data); job.bytes += event.data.size; }
          if (job.bytes > 16 * 1024 * 1024) { onError('A gravação excedeu 16 MB. Grave um áudio menor.'); stop(true); }
        };
        job.recorder.onstop = () => finish(job);
        job.recorder.onerror = () => { if (canKeep(context)) onError('A gravação foi interrompida. Grave novamente.'); stop(true); };
        job.stream.getTracks().forEach(track => track.addEventListener?.('ended', () => {
          if (active === job) { onError('O microfone foi desconectado. Grave novamente.'); stop(true); }
        }));
        job.recorder.start(250); job.started = now(); job.opened = true; onTime(0); onOpen();
        job.timer = setTimer(() => {
          if (!canKeep(context)) { stop(true); return; }
          const seconds = Math.floor((now() - job.started) / 1000); onTime(Math.min(seconds, 120));
          if (seconds >= 120) stop(false);
        }, 250);
        return true;
      } catch (error) {
        const report = active === job && canKeep(context); job.discard = true; job.finished = true; dispose(job);
        if (report) onError(error?.name === 'NotAllowedError' ? 'O navegador não liberou o microfone. Você pode anexar um áudio.' : 'Não foi possível iniciar a gravação. Confira o microfone e tente novamente.');
        return false;
      }
    }
    return {start, stop, cancel: () => stop(true), get active() { return active !== null; }};
  }
  const api = {format, createRecorder};
  if (typeof module === 'object' && module.exports) module.exports = api;
  else root.ReceptionMedia = api;
})(typeof window === 'object' ? window : globalThis);
