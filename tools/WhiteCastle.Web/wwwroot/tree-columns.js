import { element, picture, seatNames } from './ui.js';

export function treeNodeLabel(tree) {
  if (!tree.path.length) return '根节点';
  if (tree.roundRoll) return '轮末随机骰点';
  if (tree.kind === 'chance') return '随机节点';
  if (tree.kind === 'terminal') return '终局';
  return tree.hand ? '第 ' + tree.hand + ' 手 · ' + seatNames[tree.seat] : '开局选牌 · ' + seatNames[tree.seat];
}

export function renderTreeColumns(container, current, ancestors, tree, navigate, formatCount) {
  const scrollPositions = new Map(Array.from(container.querySelectorAll('.ancestor-tree-column'), column =>
    [column.dataset.path, column.querySelector('.tree-column-branches').scrollTop]));
  const columns = ancestors.map((ancestor, index) => {
    const path = ancestor.path.join();
    const selected = (ancestors[index + 1] ?? tree).path[ancestor.path.length];
    const heading = element('h3', 'tree-column-heading');
    const selectNode = element('button', 'button execute tree-column-select', treeNodeLabel(ancestor));
    selectNode.type = 'button';
    selectNode.addEventListener('click', () => navigate(ancestor.path));
    heading.append(selectNode);
    const branches = element('div', 'tree-column-branches', ...ancestor.actions.map(action => {
      const expanded = action.link === selected;
      const description = element('span', 'tree-column-label', action.label);
      const button = element('button', 'tree-column-branch', ...(action.asset ? [picture(action.asset)] : []),
        description, element('span', 'tree-column-count', formatCount(ancestor.kind === 'chance' ? action.naturalVisits : action.visits)));
      button.type = 'button';
      button.dataset.action = action.id;
      button.dataset.closed = String(Boolean(action.closed));
      button.dataset.filtered = String(Boolean(action.filteredOut));
      button.setAttribute('aria-expanded', String(expanded));
      button.title = action.label;
      button.addEventListener('click', () => navigate([...ancestor.path, action.link], true));
      return button;
    }));
    const column = element('section', 'tree-column ancestor-tree-column', heading, branches);
    column.dataset.path = path;
    column.setAttribute('aria-label', treeNodeLabel(ancestor));
    return column;
  });
  for (const column of container.querySelectorAll('.ancestor-tree-column')) column.remove();
  current.before(...columns);
  for (const column of columns) {
    const branches = column.querySelector('.tree-column-branches');
    branches.scrollTop = scrollPositions.get(column.dataset.path) ?? 0;
    const expanded = branches.querySelector('[aria-expanded="true"]');
    if (expanded && (expanded.offsetTop < branches.scrollTop ||
        expanded.offsetTop + expanded.offsetHeight > branches.scrollTop + branches.clientHeight)) {
      branches.scrollTop = expanded.offsetTop - branches.clientHeight / 2;
    }
  }
}
