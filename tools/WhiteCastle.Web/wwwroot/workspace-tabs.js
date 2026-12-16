const tabList = document.getElementById('workspace-tabs');
const tabs = [...tabList.querySelectorAll('[role="tab"]')];
const panelId = tab => tab.getAttribute('aria-controls');

export function showWorkspacePanel(id) {
  if (!tabs.some(tab => panelId(tab) === id && !tab.hidden)) return;
  for (const tab of tabs) {
    const selected = panelId(tab) === id;
    tab.setAttribute('aria-selected', String(selected));
    tab.tabIndex = selected ? 0 : -1;
    document.getElementById(panelId(tab)).hidden = !selected;
  }
}

export function setWorkspacePanelAvailable(id, available) {
  const tab = tabs.find(tab => panelId(tab) === id);
  if (!available && tab.getAttribute('aria-selected') === 'true') {
    const restoreFocus = document.getElementById(id).contains(document.activeElement) || document.activeElement === tab;
    showWorkspacePanel(panelId(tabs[0]));
    if (restoreFocus) tabs[0].focus();
  }
  tab.hidden = !available;
}

tabList.addEventListener('click', event => {
  const tab = event.target.closest('[role="tab"]');
  if (tab) showWorkspacePanel(panelId(tab));
});

tabList.addEventListener('keydown', event => {
  const tab = event.target.closest('[role="tab"]');
  if (!tab) return;
  const visible = tabs.filter(candidate => !candidate.hidden);
  const index = visible.indexOf(tab);
  const targets = {
    ArrowLeft: (index - 1 + visible.length) % visible.length,
    ArrowRight: (index + 1) % visible.length,
    Home: 0,
    End: visible.length - 1
  };
  const next = visible[targets[event.key]];
  if (!next) return;
  event.preventDefault();
  showWorkspacePanel(panelId(next));
  next.focus();
});
