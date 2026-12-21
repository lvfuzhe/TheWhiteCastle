async function refreshMemory() {
  let text = '服务内存 —';
  try {
    const response = await fetch('/api/memory', { cache: 'no-store', signal: AbortSignal.timeout(5000) });
    if (!response.ok) throw new Error();
    const { workingSetBytes } = await response.json();
    const mib = workingSetBytes / 1048576;
    text = '服务内存 ' + (mib >= 1024 ? (mib / 1024).toFixed(2) + ' GiB' : Math.round(mib) + ' MiB');
  } catch {
    text = '服务内存 暂不可用';
  } finally {
    for (const label of document.querySelectorAll('.service-memory')) label.textContent = text;
    setTimeout(refreshMemory, 1000);
  }
}
refreshMemory();
