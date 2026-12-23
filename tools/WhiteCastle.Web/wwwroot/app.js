import { artUrl, diceAsset, element, picture, seatNames } from './ui.js';
import { renderTreeColumns, treeNodeLabel } from './tree-columns.js';
import { setWorkspacePanelAvailable, showWorkspacePanel } from './workspace-tabs.js';
import { renderTable } from './table.js';

const byId = id => document.getElementById(id);
const fields = byId('editor-fields');
const editor = byId('editor-content');
const stageSelect = byId('edit-stage');
const actions = byId('actions');
const treeColumns = byId('tree-columns');
const currentColumn = byId('current-tree-column');
const ownStrategy = byId('own-strategy');
const opponentStrategy = byId('opponent-strategy');
const configurationList = byId('configuration-list');
const searchArchiveList = byId('search-archive-list');
const phaseLabels = { Draft: '起始选牌', Playing: '放骰 / 行动', RoundEnd: '园丁结算', Finished: '终局' };
const formatter = new Intl.NumberFormat('zh-CN');
const configurationTime = new Intl.DateTimeFormat('zh-CN', { dateStyle: 'short', timeStyle: 'medium' });

let catalog, position, editPosition, edits;
let tab = 'board', dirty = false, busy = false, activeSearch;
let actionRows = new Map();
let configurations = [];
let searchArchives = [];
let analysisMode = 'search';
const comparisonHelp = '均衡采样给所有开启的动作追加等量样本，也可勾选动作补采样。';
let currentTree, rootSamples = 0;
const terminalLabels = ['己方终局均分', '对手终局均分', '平均分差', '模拟胜率', '分差标准差', '分差 95% 区间'];
const roundRollLabel = '新一轮骰点 · ';
const roundRollPreviewLimit = 50;

function option(value, label = String(value)) {
  return [value, label];
}

function range(first, last, label) {
  return Array.from({ length: last - first + 1 }, (_, i) => option(first + i, label?.(first + i)));
}

function select(label, options, value, update) {
  const node = element('select');
  node.setAttribute('aria-label', label);
  for (const [id, description] of options) node.append(new Option(description, id));
  node.value = value;
  node.addEventListener('change', () => {
    update(Number(node.value));
    markDirty();
  });
  return node;
}

function number(label, value, min, max, update) {
  const node = element('input');
  Object.assign(node, { type: 'number', value, min, max, required: true });
  node.setAttribute('aria-label', label);
  node.addEventListener('input', () => {
    update(node.valueAsNumber);
    markDirty();
  });
  return node;
}

function labelled(label, input) {
  return element('label', '', element('span', '', label), input);
}

function card(label, list, value, update) {
  const artwork = picture(list.find(item => item.id === value)?.asset, 'card-art');
  const input = select(label, list.map(item => option(item.id, '#' + item.id + ' · ' + item.label)), value, id => {
    artwork.src = artUrl(list.find(item => item.id === id).asset);
    update(id);
  });
  return element('div', 'card', element('span', 'card-caption', label), artwork, input);
}

function section(title, ...content) {
  return element('section', 'editor-section', element('h3', '', title), ...content);
}

function details(title, ...content) {
  return element('details', 'editor-section details', element('summary', '', title), element('div', '', ...content));
}

function cardByIds(ids) {
  return catalog.cards.filter(item => ids.includes(item.id));
}

function stageLabel(hand, roundEnd) {
  if (roundEnd) return '第 ' + hand / 6 + ' 轮 · 园丁结算';
  return hand ? '第 ' + hand + ' 手' : '起始选牌';
}

function setEditPosition(next, stage = null) {
  editPosition = next;
  edits = structuredClone({ revision: next.revision, board: next.board, players: next.players, heronLeader: next.heronLeader, stage });
  const current = !stage && (next.phase === 'RoundEnd' || next.phase === 'Draft' && !next.firstEditable);
  stageSelect.querySelector('[value="current"]')?.remove();
  if (current) {
    const label = next.phase === 'Draft' ? '起始选牌 · 第二位选牌'
      : stageLabel(next.hand, true) + (next.waitingForRoll ? ' · 等待掷骰' : ' · 当前进度');
    const item = new Option(label, 'current');
    item.disabled = true;
    stageSelect.prepend(item);
  }
  stageSelect.value = current ? 'current' : stage?.roundEnd ? 'garden-' + stage.hand : next.hand;
  stageSelect.dataset.selected = stageSelect.value;
}

function editorNote() {
  if (!position.editable) return '结算完成后可编辑局面，也可以生成指定手数的局面。';
  if (edits.stage?.hand === 0) return '回到起始选牌会重置双方的个人版图与资源。请核对三组起始牌。';
  if (edits.stage?.roundEnd) return '按下轮先手顺序重新结算。只有桥上仍有骰子的花园能领取收益，无人可领取时进入掷骰。已领取的收益会保留。';
  if (edits.stage && position.phase === 'Draft') return '已按顺序补选剩余起始组合，按手数调整骰子。可在玩家页修改卡牌和资源。';
  if (edits.stage) return '已按手数调整落点，新增的已放骰暂放水井。可继续修改落点和玩家状态。';
  if (position.pendingGardeners?.length) return '待结算的园丁保留在原花园。可在领取收益前应用卡牌和资源修改。';
  return '';
}

function renderEditor() {
  const message = editorNote();
  const warning = message ? [element('p', 'editor-warning', message)] : [];
  editor.replaceChildren(...warning, ...(tab === 'board' ? renderBoard() : renderPlayer(Number(tab))));
  for (const button of byId('tabs').querySelectorAll('button')) {
    button.setAttribute('aria-pressed', String(button.dataset.tab === tab));
  }
}

function showTable() {
  let active = editPosition.active;
  let waitingForRoll = editPosition.waitingForRoll;
  const first = edits.board.first;
  if (editPosition.editable && editPosition.phase === 'Playing') active = editPosition.hand % 2 ? first : 1 - first;
  if (editPosition.editable && editPosition.phase === 'Draft') active = editPosition.firstEditable ? 1 - first : first;
  if (edits.stage?.roundEnd) {
    active = [first, 1 - first].find(seat => edits.players[seat].gardeners.some(garden =>
      garden >= 0 && edits.board.dice.some(die => die.space === -1 && die.color === (garden >> 1))));
    waitingForRoll = active === undefined;
  }
  const { phase, round, hand } = editPosition;
  const stamp = phase === 'Draft' ? '' : '第 ' + round + ' 轮 · ' + (phase === 'RoundEnd' ? '' : '第 ' + hand + ' 手 · ');
  const actor = phase === 'Finished' ? '' : waitingForRoll ? ' · 等待掷骰' : ' · ' + seatNames[active] + '行动';
  byId('position-caption').textContent = (edits.stage ? '预览 · ' : '') + stamp + phaseLabels[phase] + actor;
  renderTable(byId('tabletop'), catalog, { ...editPosition, active }, edits, focusEditor);
}

function focusEditor(targetTab, label) {
  if (tab !== targetTab) {
    tab = targetTab;
    renderEditor();
  }
  showWorkspacePanel('position-editor');
  const input = [...editor.querySelectorAll('select, input')].find(node => node.getAttribute('aria-label') === label);
  if (input) {
    const group = input.closest('details');
    if (group) group.open = true;
  }
  if (input && !input.matches(':disabled')) input.focus();
  else (input?.closest('.editor-section') ?? byId('position-editor')).scrollIntoView({ block: 'nearest' });
}

function renderBoard() {
  const b = edits.board;
  const firstLabel = editPosition.phase === 'RoundEnd' ? '下轮先手' : '本轮先手';
  const first = select(firstLabel, seatNames.map((name, i) => option(i, name)), b.first, value => { b.first = value; });
  first.disabled = !editPosition.firstEditable;
  const lead = select('白鹭同格时领先', seatNames.map((name, i) => option(i, name)), edits.heronLeader,
    value => { edits.heronLeader = value; });
  const rooms = b.rooms.map((value, i) => {
    if (!value) return element('div', 'card', catalog.spaces[i] + ' · 待补牌');
    const item = card(catalog.spaces[i], cardByIds(i < 3 ? catalog.stewards : catalog.diplomats), value,
      id => { b.rooms[i] = id; });
    const start = i < 3 ? i * 3 : 9 + (i - 3) * 2;
    const colors = range(start, start + (i < 3 ? 2 : 1)).map(([index], row) =>
      select(catalog.spaces[i] + '第 ' + (row + 1) + ' 行骰色', catalog.colors.map((name, c) => option(c, name)),
        b.roomColors[index], color => { b.roomColors[index] = color; }));
    item.append(element('div', 'fields', ...colors));
    return item;
  });

  const placementCount = element('span');
  function updateDiceCount() {
    const target = editPosition.phase === 'RoundEnd' ? 6 : editPosition.hand ? (editPosition.hand - 1) % 6 : 0;
    placementCount.textContent = '已放置 ' + b.dice.filter(die => die.space >= 0).length + (editPosition.editable ? ' · 应放 ' + target : ' / 9');
  }
  const dice = catalog.colors.map((color, i) => {
    const side = select(color + '桥单骰位置', [option(0, '左端'), option(1, '右端')], (b.rightBridgeMask >> i) & 1,
      value => { b.rightBridgeMask = (b.rightBridgeMask & ~(1 << i)) | (value << i); });
    function updateSide() {
      side.parentElement.hidden = b.dice.filter(die => die.color === i && die.space < 0).length !== 1;
    }
    const heading = element('div', 'dice-color', element('strong', '', color + '骰'), labelled('单骰', side));
    const items = b.dice.filter(die => die.color === i).map((die, index) => {
      const icon = picture(diceAsset(i, die.value));
      const name = color + '骰 ' + (index + 1);
      const face = select(name + '点数', range(1, 6), die.value, value => {
        die.value = value;
        icon.src = artUrl(diceAsset(i, value));
      });
      const spots = [option(-1, '桥上'), ...catalog.spaces.map((label, id) => option(id, label)).filter(([id]) => id < 8 || (id - 8) % 3 === i)];
      const location = select(name + '位置', spots, die.space, value => {
        die.space = value;
        updateDiceCount();
        updateSide();
      });
      return element('div', 'die', icon, face, location);
    });
    updateSide();
    return element('div', 'dice-group', heading, element('div', 'dice-grid', ...items));
  });
  updateDiceCount();

  const gardens = b.gardens.map((value, i) => card(catalog.colors[i >> 1] + '桥 · ' + (i % 2 === 0 ? '岩石' : '植物'),
    catalog.gardens.filter(item => (item.id > 5) === (i % 2 === 1)), value, id => { b.gardens[i] = id; }));
  const yards = b.yards.map((value, i) => card(['1 铁训练场', '3 铁训练场', '5 铁训练场 · 左', '5 铁训练场 · 右'][i],
    catalog.yards.filter(item => (item.id >= 8) === (i === 0 || i === 3)), value, id => { b.yards[i] = id; }));
  const well = b.well.map((value, i) => {
    const name = '水井板块 ' + (i + 1);
    return labelled(name, select(name, ['钱币', '任意资源', '粮食', '珍珠', '铁'].map((label, id) => option(id, label)),
      value, id => { b.well[i] = id; }));
  });

  const topCourtiers = edits.players.flatMap((p, seat) => p.courtiers.flatMap((room, piece) =>
    room === 6 ? [option(seat * 5 + piece, seatNames[seat] + ' · 家臣 ' + (piece + 1))] : []));
  const favors = b.favors.map((value, i) => {
    const name = '恩惠 ' + (i + 1);
    return labelled(name, select(name, [option(-1, '未领取'), ...topCourtiers], value, id => { b.favors[i] = id; }));
  });
  const draft = b.draftResources.flatMap((value, i) => value ? [
    card('组合 ' + (i + 1) + ' · 资源牌', catalog.starting, value, id => { b.draftResources[i] = id; }),
    card('组合 ' + (i + 1) + ' · 行动牌', cardByIds([301, 302, 303]), b.draftActions[i], id => { b.draftActions[i] = id; })
  ] : []);

  return [
    section('行动顺序', element('div', 'fields', labelled(firstLabel, first), labelled('白鹭同格时领先', lead))),
    ...(editPosition.phase === 'Draft' ? [section('起始组合', element('div', 'card-grid', ...draft))] : []),
    element('section', 'editor-section', element('div', 'dice-header', element('h3', '', '桥骰与落点'), placementCount),
      ...(currentTree?.roundRoll && !edits.stage ? [element('p', 'dice-note', '这里是上一轮的骰子。若要指定下一轮骰点，请使用「重置骰子」。')] : []), ...dice),
    section('城堡房间', element('div', 'card-grid', ...rooms)),
    details('花园与训练场', element('div', 'card-grid', ...gardens), element('h3', '', '训练场'), element('div', 'card-grid', ...yards)),
    details('水井与大名房间', element('div', 'fields', ...well), element('h3', '', '大名牌'),
      element('div', 'card-grid', card('大名牌', catalog.daimyo, b.daimyo, id => { b.daimyo = id; })),
      element('div', 'fields', ...favors))
  ];
}

function renderPlayer(seat) {
  const p = edits.players[seat];
  const resources = p.resources.map((value, i) => {
    const name = catalog.resources[i];
    return labelled(name, number(name, value, 0, [7, 7, 7, 999999, 5, 999999, 20][i],
      amount => { p.resources[i] = amount; }));
  });
  const members = (name, pieces, choices) => [
    element('h3', '', name),
    element('div', 'family-row', ...pieces.map((location, i) => {
      const label = name + ' ' + (i + 1);
      const input = select(label, choices, location, id => {
        pieces[i] = id;
        if (name === '家臣' && id !== 6) {
          edits.board.favors = edits.board.favors.map(favor => favor === seat * 5 + i ? -1 : favor);
        }
      });
      const pending = !edits.stage && name === '园丁' && position.pendingGardeners?.includes(seat * 5 + i);
      input.disabled = Boolean(pending);
      return labelled(pending ? label + '（待结算）' : label, input);
    }))
  ];
  const family = element('section', 'editor-section',
    ...members('家臣', p.courtiers, [option(-1, '个人版图'), option(0, '城门'),
      ...catalog.spaces.slice(0, 5).map((name, i) => option(i + 1, name)), option(6, '大名房间')]),
    ...members('园丁', p.gardeners, [option(-1, '个人版图'), ...range(0, 5, i => '花园 ' + (i + 1))]),
    ...members('武士', p.warriors, [option(-1, '个人版图'), ...range(0, 2, i => '训练场 ' + (i + 1))]));

  const cards = [];
  if (editPosition.phase !== 'Draft' && p.actionCard) {
    cards.push(section('个人卡牌', element('div', 'card-grid',
      card('行动牌', catalog.cards, p.actionCard, id => { p.actionCard = id; }),
      card('起始资源牌', catalog.starting, p.startingResource, id => { p.startingResource = id; }))));
    const options = catalog.cards.map(item => option(item.id, '#' + item.id + ' · ' + item.label));
    const lanternRows = element('div');
    function renderLantern() {
      lanternRows.replaceChildren(...p.lanternCards.map((id, i) => {
        const remove = element('button', 'button secondary', '移除');
        remove.type = 'button';
        remove.addEventListener('click', () => {
          p.lanternCards.splice(i, 1);
          markDirty();
          renderLantern();
        });
        return element('div', 'lantern-row', select('灯笼牌 ' + (i + 1), options, id, value => { p.lanternCards[i] = value; }), remove);
      }));
    }
    renderLantern();
    const add = element('button', 'button secondary', '添加灯笼牌');
    add.type = 'button';
    add.addEventListener('click', () => {
      p.lanternCards.push(301);
      markDirty();
      renderLantern();
    });
    cards.push(details('灯笼牌（起始牌由起始资源决定）', lanternRows, add));
  }
  return [section('资源与分数', element('div', 'fields', ...resources)), ...cards, family];
}

function markDirty() {
  dirty = true;
  showTable();
  updateControls();
}

function updateControls() {
  const held = busy || Boolean(activeSearch);
  fields.disabled = held || !position?.editable;
  byId('apply').disabled = held || !position?.editable || !dirty;
  byId('discard-edits').hidden = !dirty;
  byId('discard-edits').disabled = held;
  byId('edit-status').hidden = !dirty;
  byId('generate').disabled = held;
  byId('hand').disabled = held;
  byId('seed').disabled = held;
  byId('configuration-name').disabled = held || !position;
  byId('save-config').disabled = held || !position;
  configurationList.disabled = held || configurations.length === 0;
  byId('load-config').disabled = held || !position || !configurationList.value;
  byId('bga-import-fields').disabled = held || !position;
  byId('search-name').disabled = held || !rootSamples;
  byId('save-search').disabled = held || !position || !rootSamples;
  searchArchiveList.disabled = held || !searchArchives.length;
  byId('load-search').disabled = held || !position || !searchArchiveList.value;
  const locked = held || dirty || !position;
  for (const button of treeColumns.querySelectorAll('.ancestor-tree-column button')) button.disabled = locked;
  byId('roll-dice-fields').disabled = locked;
  const depth = currentTree?.path.length ?? 0;
  const pathEnabled = !currentTree?.pathClosed && !currentTree?.pathFiltered;
  const canCompare = currentTree ? currentTree.kind === 'decision' && pathEnabled : Boolean(position?.actions.length);
  const canSearch = currentTree ? currentTree.kind !== 'terminal' && pathEnabled : Boolean(position?.actions.length);
  byId('start').disabled = locked || !canSearch;
  byId('start').textContent = depth ? '集中搜索当前节点' : (rootSamples ? '继续根节点搜索' : '开始搜索');
  byId('stop').disabled = !activeSearch || activeSearch.stopping || activeSearch.finished;
  ownStrategy.disabled = opponentStrategy.disabled = locked;
  byId('tree-root').disabled = locked || !depth;
  byId('tree-up').hidden = !depth;
  byId('tree-up').disabled = locked;
  for (const input of searchOptionInputs()) input.disabled = held;
  updateSearchBudget(held);
  byId('samples').disabled = byId('balance').disabled = locked || !canCompare;
  byId('compare').disabled = locked || !canCompare || ![...actionRows.values()]
    .some(row => row.selected?.checked && !row.closed && !row.filteredOut);
  const canFilter = currentTree?.canFilterPlacements;
  byId('placement-filter').hidden = !canFilter;
  byId('apply-placement-filter').disabled = locked || ![...actionRows.values()]
    .some(row => row.selected?.checked && !row.closed && row.card.dataset.action.startsWith('place:'));
  const filter = currentTree?.placementFilter;
  byId('clear-placement-filter').hidden = filter == null;
  byId('clear-placement-filter').disabled = locked;
  if (canFilter) {
    const matched = currentTree.actions.filter(action => !action.closed && filter?.includes(action.id)).length;
    byId('placement-filter-status').textContent = filter != null
      ? matched ? '本手已筛选 · 当前有 ' + matched + ' 条匹配' : '本手已筛选 · 当前无匹配，按原规则搜索'
      : '勾选主行动可在本手各条线路生效';
  }
  const openBranches = [...actionRows.values()].filter(row => !row.closed).length;
  const sort = byId('sort').value;
  const canCloseBelow = sort === 'margin' || sort === 'reply-win-rate';
  let hasOpenBelow = false;
  for (const card of Array.from(actions.children).reverse()) {
    const row = actionRows.get(card.dataset.action);
    if (!row) continue;
    row.dive.disabled = locked;
    row.reply.pathButton.disabled = row.dive.disabled;
    if (row.toggle) row.toggle.disabled = locked || (!row.closed && openBranches <= 1);
    if (row.closeBelow) {
      row.closeBelow.hidden = !canCloseBelow || row.closed || !hasOpenBelow;
      row.closeBelow.disabled = locked;
    }
    if (row.selected) row.selected.disabled = locked || !canCompare || row.closed;
    if (!row.closed) hasOpenBelow = true;
  }
}

function renderActions(previousSelections = []) {
  const chance = currentTree?.kind === 'chance';
  const entries = currentTree ? currentTree.actions : position.actions;
  actionRows = new Map();
  actions.replaceChildren();
  for (const action of entries) {
    let asset = action.asset;
    if (position.phase === 'Draft' && action.id.startsWith('draft:')) {
      const slot = Number(action.id.split(':')[1]);
      asset = position.board.draftResources[slot] ? catalog.starting.find(item => item.id === position.board.draftResources[slot])?.asset : null;
    }
    const selected = chance ? null : element('input');
    const closed = Boolean(action.closed);
    const actionLabel = element('span', '', action.label);
    if (selected) {
      selected.type = 'checkbox';
      selected.checked = !closed && previousSelections.includes(action.id);
      selected.setAttribute('aria-label', (currentTree?.canFilterPlacements ? '选择主行动 ' : '补采样 ') + action.label);
      selected.addEventListener('change', updateControls);
    }
    const text = element(chance ? 'div' : 'label', 'action-description',
      ...(selected ? [selected] : []), ...(asset ? [picture(asset)] : []), actionLabel);
    const percent = element('strong', '', '—');
    const count = element('small');
    const exploration = element('small', 'reply-status', '降低采样频率');
    exploration.title = '该动作的胜率估计区间暂时落后，搜索仍会定期复查。';
    exploration.hidden = true;
    const meter = element('meter');
    meter.max = 1;
    meter.setAttribute('aria-label', action.label + (chance ? '的自然抽样占比' : '的访问占比'));
    const dive = element('button', 'button execute dive', '深入');
    dive.setAttribute('aria-label', '深入 ' + action.label);
    dive.addEventListener('click', () => inspectTree(action.id));
    const toggleLabel = closed ? '重新开启' : '关闭';
    const toggle = chance ? null : element('button', 'button execute branch-toggle', toggleLabel);
    toggle?.setAttribute('aria-label', toggleLabel + '分支 ' + action.label);
    toggle?.addEventListener('click', () => toggleBranch(action.id, !closed));
    const closeBelow = chance ? null : element('button', 'button execute branch-toggle', '关闭下方');
    if (closeBelow) {
      closeBelow.hidden = true;
      closeBelow.setAttribute('aria-label', '关闭「' + action.label + '」下方的所有分支');
      closeBelow.addEventListener('click', () => {
        const cards = Array.from(actions.children);
        const below = cards.slice(cards.indexOf(actionRows.get(action.id).card) + 1)
          .filter(card => card.dataset.closed === 'false')
          .map(card => card.dataset.action);
        toggleBranch(action.id, true, below);
      });
    }
    const terminalValues = terminalLabels.map((_, i) => element('strong', i === 2 ? 'margin' : '', '—'));
    const terminal = element('p', 'action-terminal',
      ...terminalLabels.map((label, i) => element('span', '', label + ' ', terminalValues[i])));
    terminal.children[3].title = '根据当前各分支的访问次数加权，包含探索和早期模拟样本';
    terminal.lastChild.title = '根据搜索样本估算，供比较用';
    const scope = element('span');
    const value = element('strong');
    const margin = element('strong');
    const marginLabel = element('span');
    const status = element('span', 'reply-status');
    const coverage = element('span', 'reply-coverage');
    const pathButton = element('button', 'button execute reply-path');
    const panel = element('div', 'action-reply',
      element('p', '', scope, value, status, coverage,
        element('span', 'reply-margin', marginLabel, margin)), pathButton);
    panel.hidden = true;
    pathButton.type = 'button';
    const reply = { panel, scope, value, marginLabel, margin, status, coverage, pathButton };
    pathButton.addEventListener('click', () => {
      if (!currentTree.roundRoll && reply.path?.length) inspectTree(null, [...currentTree.path, ...reply.path]);
    });
    const buttons = element('div', 'branch-buttons', ...(closeBelow ? [closeBelow, toggle] : []), dive);
    const card = element('div', 'action', text, buttons,
      element('div', 'action-number', element('span', '', percent, exploration), count), meter, terminal, panel);
    card.dataset.action = action.id;
    card.dataset.closed = String(closed);
    actionRows.set(action.id, { card, actionLabel, percent, count, exploration, meter, dive, toggle, closeBelow, selected, terminalValues,
      filteredOut: Boolean(action.filteredOut),
      visits: 0, margin: null, replyWinRate: null, closed, reply });
    actions.append(card);
  }
  if (!actions.children.length) {
    const message = chance ? '尚未观察到随机结果。可集中搜索这个节点。'
      : currentTree?.kind === 'terminal' ? '已到终局。' : '当前局面没有合法动作。';
    actions.append(element('p', 'empty', message));
  }
}

let proofTimer;

function scheduleProof(tree) {
  clearTimeout(proofTimer);
  if (!tree?.proofPending || activeSearch) return;
  proofTimer = setTimeout(async () => {
    if (tree !== currentTree || dirty || activeSearch) return;
    if (busy) return scheduleProof(tree);
    try {
      const next = await requestTree(tree.path);
      if (tree === currentTree && !activeSearch && !busy && !dirty) showTree(next);
      else if (tree === currentTree) scheduleProof(tree);
    } catch (error) {
      if (tree === currentTree && !busy && !activeSearch) branchError(error.message);
    }
  }, 90);
}

const replyGrades = { New: '新候选', Preliminary: '初步估计', Trusted: '可信', Stable: '稳定' };
const packageLabels = ['主选包', '挑战包', '备选包'];

function showReplyStatus(element, reply, exact = reply?.exact) {
  const grade = replyGrades[reply?.confidence];
  element.title = exact || !grade ? '' : reply.confidence === 'Stable'
    ? '同一整手持续领先，至少 256 个有效样本，且通过两批复查。'
    : '可信需至少 64 个有效样本、满足主动作最低样本设置，且已实际比较对方应手。';
  element.dataset.state = exact ? 'exact' : grade ? reply.confidence : reply?.pending ? 'pending' : 'sampled';
  element.textContent = exact ? '精确求解' : grade ?? (reply?.pending ? '待验证' : '采样估计');
  if (grade && reply.pending && !exact) element.textContent += ' · 待验证';
}

function showRecommendations(tree, byAction) {
  const status = byId('tree-recommendations');
  const leader = byAction.get(tree.recommendations?.leader);
  const trusted = byAction.get(tree.recommendations?.trusted);
  status.hidden = !leader;
  if (!leader) return;
  const actor = seatNames[tree.seat] + '行动 · ';
  if (trusted === leader) {
    status.textContent = actor + '当前领先 · 可信推荐 · ' + leader.label;
    return;
  }
  const alternative = trusted
    ? '可信推荐 · ' + trusted.label + '（' + seatNames[tree.ownSeat] + '胜率 ' +
      formatReplyWinRate(trusted.reply.winRate) + '，分差 ' + formatReplyMargin(trusted.reply) + '）'
    : '暂无可信推荐';
  status.textContent = actor + '当前领先 · ' + leader.label + '　' + alternative;
}

function showTree(next) {
  scheduleProof(next);
  branchError();
  // A running service may still be serving the previous response format.
  if (next.roundRoll ?? (next.kind === 'chance' && next.actions[0]?.label.startsWith(roundRollLabel))) {
    next.roundRoll = true;
    next.roundRollOutcomes ??= next.actions.length;
    if (next.actions.length > roundRollPreviewLimit) {
      next.actions.sort((a, b) => b.naturalVisits - a.naturalVisits);
      next.actions.length = roundRollPreviewLimit;
    }
  }
  const samePath = currentTree?.path.join() === next.path.join();
  const sameActions = samePath && currentTree.actions.map(item => item.id + ':' + Boolean(item.closed)).join()
    === next.actions.map(item => item.id + ':' + Boolean(item.closed)).join();
  const sameFilter = (currentTree?.placementFilter ?? []).join() === (next.placementFilter ?? []).join();
  const checked = samePath && sameFilter
    ? [...actionRows].filter(([, row]) => row.selected?.checked).map(([id]) => id)
    : next.placementFilter ?? [];
  currentTree = next;
  showTurnReuse();
  if (next.position && (!samePath || position?.revision !== next.position.revision)) showPosition(next.position, false);
  if (next.ancestors) renderTreeColumns(treeColumns, currentColumn, next.ancestors, next, navigateTree, formatter.format);
  const heading = byId('current-tree-heading');
  heading.textContent = treeNodeLabel(next);
  if (!samePath) {
    const left = currentColumn.offsetLeft;
    const right = left + currentColumn.offsetWidth;
    if (left < treeColumns.scrollLeft) treeColumns.scrollLeft = left;
    else if (right > treeColumns.scrollLeft + treeColumns.clientWidth) treeColumns.scrollLeft = right - treeColumns.clientWidth;
  }
  showRollEditor(next, samePath);
  rootSamples = next.rootSamples;
  byId('iterations').textContent = formatter.format(rootSamples);
  byId('action-count').textContent = formatter.format(next.roundRollOutcomes ?? next.actions.length);
  if (!sameActions || !sameFilter) renderActions(checked);
  if (!samePath) actions.scrollTop = 0;

  const trail = byId('tree-trail');
  trail.textContent = next.breadcrumbs.join(' › ');
  trail.title = trail.textContent;
  const chance = next.kind === 'chance';
  const summary = next.kind === 'terminal' ? '终局'
    : chance ? (next.roundRoll ? '轮末随机骰点' : '随机节点') + ' · ' + formatter.format(next.naturalVisits) + ' 次自然抽样'
    : next.path.length ? (next.hand ? '第 ' + next.hand + ' 手' : '开局选牌') + ' · ' + seatNames[next.seat] + '行动' : '当前局面';
  byId('tree-info').textContent = summary + ' · ' + formatter.format(next.samples) + ' 个终局样本'
    + (next.result.own === null ? '' : ' · 终局均分 ' + next.result.own.toFixed(1) + ' / ' + next.result.opponent.toFixed(1))
    + (next.proofPending ? ' · 正在求解末两手' : '')
    + (next.pathClosed ? ' · 路径经过已关闭分支' : next.pathFiltered ? ' · 路径经过筛选外的主行动' : '');
  showGardenSettlement(next);
  const rollWeighted = next.roundRoll || isRollWeighted(next.reply);
  const exact = next.exact;
  byId('tree-reply').hidden = !next.reply;
  byId('tree-reply-label').textContent = exact ? '最佳应手胜率' : rollWeighted ? '掷骰前加权胜率' : '最佳应手下的估计胜率';
  byId('tree-reply-seat').textContent = seatNames[next.ownSeat] ?? '';
  byId('tree-reply-value').textContent = formatReplyWinRate(exact?.winRate ?? next.reply?.winRate);
  showReplyStatus(byId('tree-reply-status'), next.reply, Boolean(exact || next.reply?.exact));
  byId('tree-reply-coverage').textContent = exact ? exact.action ?? '' : formatReplyCoverage(next.reply);
  byId('tree-reply-margin-label').textContent = rollWeighted ? '掷骰前加权终局分差 '
    : exact ? '终局分差 ' : '预计终局分差 ';
  byId('tree-reply-margin').textContent = formatReplyMargin(next.reply);
  byId('visit-label').textContent = next.roundRollOutcomes > next.actions.length
    ? '显示抽样最多的 ' + formatter.format(next.actions.length) + ' 种骰点，共 ' + formatter.format(next.roundRollOutcomes) + ' 种'
    : chance ? '随机占比按自然抽样频率计算' : '访问占比按本节点开启的分支计算';
  const byAction = new Map(next.actions.map(action => [action.id, action]));
  showRecommendations(next, byAction);
  const total = chance ? next.naturalVisits : next.outgoingVisits;
  for (const [id, row] of actionRows) {
    const action = byAction.get(id);
    if (action) {
      const leadsToRoundRoll = action.leadsToRoundRoll ?? action.reply?.moves[1]?.startsWith(roundRollLabel);
      const diveLabel = leadsToRoundRoll ? '查看骰点' : '深入';
      if (row.actionLabel.textContent !== action.label || row.dive.textContent !== diveLabel) {
        row.actionLabel.textContent = action.label;
        row.dive.textContent = diveLabel;
        row.dive.setAttribute('aria-label', diveLabel + ' ' + action.label);
      }
    }
    const visits = action?.visits ?? 0;
    row.filteredOut = Boolean(action?.filteredOut);
    const ratio = total && !row.closed && !row.filteredOut ? (chance ? action?.naturalVisits ?? 0 : visits) / total : 0;
    const result = action?.result;
    row.visits = chance ? action?.naturalVisits ?? 0 : visits;
    row.margin = result?.margin ?? null;
    row.replyWinRate = action?.reply?.winRate ?? null;
    row.percent.textContent = row.closed ? '已关闭' : row.filteredOut ? '筛选外' : total ? (ratio * 100).toFixed(1) + '%' : '—';
    row.exploration.hidden = !action?.reducedExploration;
    row.count.textContent = formatter.format(visits) + ' 次访问 / ' + formatter.format(result?.samples ?? 0) + ' 样本';
    row.meter.value = ratio;
    const values = result?.samples ? [
      result.own.toFixed(1), result.opponent.toFixed(1), formatMargin(result.margin),
      (result.winRate * 100).toFixed(1) + '%', result.marginDeviation?.toFixed(1),
      result.marginConfidence == null ? null : (result.margin - result.marginConfidence).toFixed(1)
        + ' 至 ' + (result.margin + result.marginConfidence).toFixed(1)
    ] : [];
    row.terminalValues.forEach((value, i) => { value.textContent = values[i] ?? '—'; });
    showReply(row.reply, action?.reply);
    const slot = next.recommendations?.packages?.indexOf(id);
    if (slot >= 0 && action?.reply) row.reply.status.textContent += ' · ' + packageLabels[slot];
  }
  orderRows();
  updateControls();
}

function showRollEditor(tree, samePath) {
  setWorkspacePanelAvailable('roll-editor', Boolean(tree.roundRoll));
  if (!tree.roundRoll || samePath) return;

  const example = tree.actions.find(action => action.label.startsWith(roundRollLabel));
  const faces = example?.label.slice(roundRollLabel.length).split(' → ')[0].split(/[\s,/]+/).map(Number);
  const values = faces?.length === 9 && faces.every(value => value >= 1 && value <= 6) ? faces : [1, 2, 3, 1, 2, 3, 1, 2, 3];
  byId('roll-dice').replaceChildren(...catalog.colors.map((color, index) => {
    const dice = values.slice(index * 3, index * 3 + 3).map((value, die) => {
      const name = color + '骰 ' + (die + 1);
      const input = element('select');
      for (const [face, label] of range(1, 6)) input.append(new Option(label, face));
      input.value = value;
      return labelled(name, input);
    });
    return element('div', 'dice-group', element('strong', '', color + '桥'), element('div', 'dice-grid', ...dice));
  }));
}

function formatReplyWinRate(winRate) {
  return winRate == null ? '—' : (winRate * 100).toFixed(1) + '%';
}

function formatMargin(margin) {
  return margin == null ? '—' : (margin >= 0 ? '+' : '') + margin.toFixed(1);
}

function formatReplyMargin(reply) {
  if (reply?.refillMarginMin == null || reply.refillMarginMax == null) return formatMargin(reply?.margin);
  if (reply.exact) return formatMargin(reply.margin) + '（补牌 ' + formatMargin(reply.refillMarginMin)
    + ' ~ ' + formatMargin(reply.refillMarginMax) + '）';
  return formatMargin(reply.refillMarginMin) + ' ~ ' + formatMargin(reply.refillMarginMax);
}

function showGardenSettlement(tree) {
  const details = byId('tree-settlement');
  const settled = tree.settlement;
  details.hidden = settled == null;
  if (!settled) return;
  const margin = settled.own - settled.opponent;
  const baseline = settled.fromRoot ? '从本次搜索起点计' : '从轮末园丁结算开始计';
  const scoreScope = settled.complete ? '掷骰前后盘面比分' : '当前盘面比分';
  const lines = [
    '第 ' + settled.round + ' 轮园丁' + (settled.complete ? '已结算' : '结算中'),
    scoreScope + '（' + seatNames[tree.ownSeat] + ' / ' + seatNames[1 - tree.ownSeat] + '）' +
      settled.own + ' / ' + settled.opponent,
    '盘面分差 ' + formatMargin(settled.beforeMargin) + ' → ' + formatMargin(margin) +
      '，净变化 ' + formatMargin(margin - settled.beforeMargin) + '（' + baseline + '）'
  ];
  if (settled.ownCourtiers || settled.opponentCourtiers)
    lines.push('上场或登城的家臣 ' + settled.ownCourtiers + ' / ' + settled.opponentCourtiers + '（己方 / 对手）');
  details.textContent = lines.join(' · ');
}

function formatReplyCoverage(reply) {
  const details = [];
  if (!reply?.exact && reply?.refillMarginMin != null) details.push('分差范围按已采样的补牌估计');
  if (reply?.effectiveSamples != null)
    details.push(formatter.format(Math.round(reply.effectiveSamples)) + ' 个应手有效样本');
  const coverage = reply?.coverage;
  if (coverage) details.push((coverage.conditional ? '随机路径示例 · ' : '') +
    formatter.format(coverage.covered) + '/' + formatter.format(coverage.total) +
    ' 个应手达到 ' + formatter.format(coverage.target) + ' 次');
  if (reply?.unexpandedRollWeight > 0)
    details.push('未展开骰点占估值权重 ' + (reply.unexpandedRollWeight * 100).toFixed(1) + '%');
  return details.join(' · ');
}

function isRollWeighted(reply) {
  return reply?.unexpandedRollWeight != null || reply?.stopsAtRoundRoll ||
    (reply?.stopsAtRoundRoll === undefined && reply?.moves.some(move => move.startsWith(roundRollLabel)));
}

function showReply(row, reply) {
  row.panel.hidden = !reply;
  if (!reply) return;
  const rollWeighted = !currentTree.roundRoll && isRollWeighted(reply);
  const scope = reply.exact ? '最佳应手胜率' : currentTree.roundRoll ? '该骰点下的估计胜率' : rollWeighted ? '掷骰前加权胜率' : '最佳应手下的估计胜率';
  row.scope.textContent = scope + '（' + seatNames[currentTree.ownSeat] + '） ';
  row.marginLabel.textContent = reply.exact ? '终局分差 ' : rollWeighted ? '掷骰前加权终局分差 ' : '预计终局分差 ';
  row.value.textContent = formatReplyWinRate(reply.winRate);
  row.margin.textContent = formatReplyMargin(reply);
  showReplyStatus(row.status, reply);
  row.coverage.textContent = formatReplyCoverage(reply);
  const rollIndex = reply.stopsAtRoundRoll === undefined ? reply.moves.findIndex(move => move.startsWith(roundRollLabel)) : -1;
  const moves = rollIndex < 0 ? reply.moves : reply.moves.slice(0, rollIndex);
  row.path = rollIndex < 0 ? reply.path : reply.path.slice(0, rollIndex);
  row.pathButton.hidden = currentTree.roundRoll || row.path.length === 0;
  const stopsAtRoundRoll = reply.stopsAtRoundRoll || rollIndex >= 0;
  const label = stopsAtRoundRoll ? '查看轮末骰点' : reply.sampledOutcome ? '随机结果示例'
    : reply.winRate == null ? '待验证路径' : reply.opponentMove ? '应手路径' : '终局路径';
  const move = stopsAtRoundRoll ? moves.at(-1) : reply.opponentMove || moves.at(-1);
  row.pathButton.textContent = move ? label + ' · ' + move : '';
  row.pathButton.title = moves.join(' › ');
}

function toggleBranch(id, closed, below) {
  if (dirty) return;
  return runWorkspaceRequest(async () => {
    branchError();
    const endpoint = below ? '/api/tree/branch/close-below' : '/api/tree/branch';
    const next = await (await request(endpoint, analysisPayload({
      path: currentTree?.path ?? [], id, closed, below, options: replyOptions()
    }))).json();
    showTree(next);
  }, error => branchError(error.status === 404
    ? '当前网页服务版本过旧。请重启服务并刷新页面。' : error.message));
}

function setPlacementFilter(selected) {
  return runWorkspaceRequest(async () => {
    const response = await request('/api/tree/placement-filter', analysisPayload({
      path: currentTree.path, actions: selected, options: replyOptions()
    }));
    showTree(await response.json());
  }, error => branchError(error.message));
}

byId('apply-placement-filter').addEventListener('click', () => setPlacementFilter([...actionRows]
  .filter(([id, row]) => id.startsWith('place:') && row.selected?.checked && !row.closed).map(([id]) => id)));
byId('clear-placement-filter').addEventListener('click', () => setPlacementFilter([]));

function branchError(message = '') {
  const status = byId('branch-error');
  status.textContent = message;
  status.hidden = !message;
}

async function requestTree(path = [], fold = false) {
  const payload = analysisPayload({ path, fold, options: replyOptions() });
  return (await request('/api/tree', payload, AbortSignal.timeout(10000))).json();
}

function navigateTree(path, fold = false) {
  if (dirty) return;
  return runWorkspaceRequest(async () => showTree(await requestTree(path, fold)));
}

function inspectTree(actionId, path) {
  if (actionId == null) return navigateTree(path);
  if (dirty) return;
  return runWorkspaceRequest(async () => {
    const node = currentTree ?? await requestTree();
    const link = node.actions.find(action => action.id === actionId)?.link;
    showTree(link == null ? node : await requestTree([...node.path, link], true));
  });
}

function orderRows() {
  const rows = [...actionRows.values()];
  const sort = byId('sort').value;
  if (sort === 'visits') rows.sort((a, b) => b.visits - a.visits);
  if (sort === 'margin') rows.sort((a, b) =>
    (b.margin ?? -Infinity) - (a.margin ?? -Infinity));
  if (sort === 'reply-win-rate') rows.sort((a, b) =>
    (b.replyWinRate ?? -Infinity) - (a.replyWinRate ?? -Infinity));
  rows.forEach((row, index) => {
    if (actions.children[index] !== row.card) actions.insertBefore(row.card, actions.children[index]);
  });
}

function setStatus(state) {
  const status = byId('search-status');
  status.dataset.state = state;
  status.textContent = {
    idle: '待开始', running: analysisMode === 'compare' ? '采样中' : '搜索中',
    waiting: '等待搜索进度…',
    stopping: '正在停止', stopped: '已停止', complete: '已完成', error: '分析中断'
  }[state];
}

function resetAnalysis() {
  currentTree = undefined;
  showTurnReuse();
  rootSamples = 0;
  setWorkspacePanelAvailable('roll-editor', false);
  for (const column of treeColumns.querySelectorAll('.ancestor-tree-column')) column.remove();
  byId('current-tree-heading').textContent = '根节点';
  branchError();
  renderActions();
  byId('iterations').textContent = '0';
  byId('action-count').textContent = formatter.format(position?.actions.length ?? 0);
  byId('tree-trail').textContent = byId('tree-trail').title = '';
  byId('tree-info').textContent = '点击动作旁的「深入」浏览后续节点。';
  byId('tree-settlement').hidden = true;
  byId('tree-reply').hidden = true;
  byId('tree-recommendations').hidden = true;
  byId('visit-label').textContent = '访问占比按本节点开启的分支计算';
  byId('comparison-progress').textContent = comparisonHelp;
  setStatus('idle');
  updateControls();
}

function notice(message = '', tone = 'error') {
  const node = byId('notice');
  node.textContent = message;
  node.dataset.tone = tone;
  node.hidden = !message;
}

async function request(path, payload, signal) {
  const response = await fetch(path, payload === undefined ? { signal } : {
    signal, method: 'POST', body: JSON.stringify(payload), headers: { 'Content-Type': 'application/json' }
  });
  if (!response.ok) {
    const problem = await response.json().catch(() => ({}));
    const error = new Error(problem.error || '请求失败（' + response.status + '）');
    error.status = response.status;
    throw error;
  }
  return response;
}

function showPosition(next, resetTree = true) {
  position = next;
  for (const [seat, name] of (next.seatNames ?? ['玩家 1', '玩家 2']).entries()) {
    seatNames[seat] = name;
    document.querySelector('#tabs [data-tab="' + seat + '"]').textContent = name;
  }
  setEditPosition(next);
  dirty = false;
  byId('hand').value = next.hand;
  showTable();
  if (resetTree) resetAnalysis();
  renderEditor();
}

async function showNewPosition(next) {
  showPosition(next);
  showTree(await requestTree());
}

async function runWorkspaceRequest(action, showError = error => notice(error.message)) {
  if (busy || activeSearch) return;
  busy = true;
  notice();
  updateControls();
  try {
    await action();
  } catch (error) {
    showError(error);
  } finally {
    busy = false;
    updateControls();
  }
}

function changePosition(path, payload) {
  return runWorkspaceRequest(async () => {
    const response = await request(path, payload);
    await showNewPosition(await response.json());
  });
}

function showConfigurations(selectedId = configurations[0]?.id) {
  configurationList.replaceChildren(...configurations.map(({ id, name, hand, roundEnd, savedAt }) => {
    const phase = stageLabel(hand, roundEnd);
    return new Option(name + ' · ' + phase + ' · ' + configurationTime.format(new Date(savedAt)), id);
  }));
  if (!configurations.length) configurationList.add(new Option('暂无配置', ''));
  else configurationList.value = selectedId;
}

function showSearchArchives(selectedId = searchArchives[0]?.id) {
  searchArchiveList.replaceChildren(...searchArchives.map(({ id, name, hand, roundEnd, samples, savedAt }) => {
    const phase = stageLabel(hand, roundEnd);
    return new Option(name + ' · ' + phase + ' · ' + formatter.format(samples) + ' 样本 · '
      + configurationTime.format(new Date(savedAt)), id);
  }));
  if (!searchArchives.length) searchArchiveList.add(new Option('暂无搜索存档', ''));
  else searchArchiveList.value = selectedId;
}

function searchArchiveStatus(message, tone = 'ok') {
  const status = byId('search-archive-status');
  status.hidden = !message;
  status.textContent = message;
  status.dataset.tone = tone;
}

searchArchiveList.addEventListener('change', updateControls);
byId('save-search-form').addEventListener('submit', event => {
  event.preventDefault();
  if (!rootSamples || !validateSearchOptions() || !byId('samples').reportValidity() ||
      !byId('seed').reportValidity()) return;
  const payload = {
    revision: position.revision, name: byId('search-name').value, path: currentTree.path,
    setup: { seed: byId('seed').valueAsNumber, hand: position.hand },
    settings: {
      ownStrategy: ownStrategy.value, opponentStrategy: opponentStrategy.value,
      options: searchOptions(), samples: byId('samples').valueAsNumber
    }
  };
  runWorkspaceRequest(async () => {
    searchArchiveStatus('正在保存…');
    try {
      const saved = await (await request('/api/search/archives', payload)).json();
      searchArchives.unshift(saved);
      showSearchArchives(saved.id);
      searchArchiveStatus('已保存「' + saved.name + '」。');
    } catch (error) {
      searchArchiveStatus(error.message, 'error');
    }
  });
});

byId('load-search-form').addEventListener('submit', event => {
  event.preventDefault();
  const selected = searchArchives.find(archive => archive.id === searchArchiveList.value);
  if (!selected) return;
  runWorkspaceRequest(async () => {
    searchArchiveStatus('正在载入…');
    try {
      const saved = await (await request('/api/search/archives/load', { id: selected.id, revision: position.revision })).json();
      ownStrategy.value = saved.settings.ownStrategy;
      opponentStrategy.value = saved.settings.opponentStrategy;
      byId('minimum-samples').value = saved.settings.options.minimumSamples;
      byId('exploration-rate').value = +(saved.settings.options.explorationRate * 100).toPrecision(15);
      byId('reply-review-percent').value = saved.settings.options.replyReviewPercent;
      byId('reply-review-samples').value = saved.settings.options.replyReviewSamples;
      byId('hierarchical-search').checked = saved.settings.options.hierarchicalSearch ?? true;
      byId('subaction-minimum').value = saved.settings.options.subactionMinimumSamples ?? 4;
      byId('subaction-exploration').value = +((saved.settings.options.subactionExplorationRate ?? .15) * 100).toPrecision(15);
      byId('samples').value = saved.settings.samples;
      byId('seed').value = saved.setup.seed;
      byId('search-name').value = selected.name;
      showPosition(saved.position);
      showTree(saved.tree);
      setStatus('stopped');
      searchArchiveStatus('已载入「' + selected.name + '」，可继续搜索。');
    } catch (error) {
      searchArchiveStatus(error.message, 'error');
    }
  });
});

configurationList.addEventListener('change', updateControls);
byId('save-configuration').addEventListener('submit', event => {
  event.preventDefault();
  if (!byId('seed').reportValidity() || dirty && !byId('editor-form').reportValidity()) return;
  const name = byId('configuration-name').value;
  const setup = { seed: byId('seed').valueAsNumber, hand: editPosition.hand };
  runWorkspaceRequest(async () => {
    const response = await request('/api/configurations', {
      revision: position.revision, name, setup, edits: dirty ? edits : null, path: currentTree?.path ?? []
    });
    const saved = await response.json();
    configurations.unshift(saved);
    showConfigurations(saved.id);
    notice('已保存「' + saved.name + '」。', 'success');
  });
});

byId('load-configuration').addEventListener('submit', event => {
  event.preventDefault();
  const selected = configurations.find(configuration => configuration.id === configurationList.value);
  if (!selected) return;
  runWorkspaceRequest(async () => {
    const response = await request('/api/configurations/load', { id: selected.id, revision: position.revision });
    const saved = await response.json();
    byId('seed').value = saved.setup.seed;
    await showNewPosition(saved.position);
    notice('已载入「' + selected.name + '」。', 'success');
  });
});

byId('setup').addEventListener('submit', event => {
  event.preventDefault();
  changePosition('/api/setup', { seed: byId('seed').valueAsNumber, hand: Number(byId('hand').value) });
});
const bgaUsername = byId('bga-username');
const bgaPassword = byId('bga-password');
const bgaRemember = byId('bga-remember');
let bgaLogin;

function showBgaLogin() {
  const matches = Boolean(bgaLogin?.username) && bgaUsername.value.trim() === bgaLogin.username;
  const canReuse = matches && (bgaLogin.hasSession || bgaLogin.hasSavedPassword);
  bgaPassword.required = !canReuse;
  bgaPassword.placeholder = canReuse ? '留空使用已有登录' : '';
  byId('bga-forget').hidden = !bgaLogin?.username;
  byId('bga-login-status').textContent = bgaLogin?.storageError ? '本机登录设置无法读取或保存'
    : !matches ? '' : bgaLogin.hasSavedPassword ? '密码已保存在本机' : bgaLogin.hasSession ? '已缓存登录会话' : '';
}

async function refreshBgaLogin(fillAccount = false) {
  const response = await fetch('/api/bga/login', { cache: 'no-store' });
  if (!response.ok) return;
  bgaLogin = await response.json();
  if (fillAccount && !bgaUsername.value) bgaUsername.value = bgaLogin.username ?? '';
  bgaRemember.checked = bgaLogin.rememberPassword;
  showBgaLogin();
}

bgaUsername.addEventListener('input', showBgaLogin);
bgaRemember.addEventListener('change', () => runWorkspaceRequest(async () => {
  try {
    bgaLogin = await (await request('/api/bga/login/remember', { rememberPassword: bgaRemember.checked })).json();
  } finally {
    bgaRemember.checked = bgaLogin?.rememberPassword ?? true;
    showBgaLogin();
  }
}));
byId('bga-forget').addEventListener('click', () => runWorkspaceRequest(async () => {
  bgaLogin = await (await request('/api/bga/login/forget', {})).json();
  bgaUsername.value = bgaPassword.value = '';
  showBgaLogin();
}));

byId('bga-import').addEventListener('submit', event => {
  event.preventDefault();
  runWorkspaceRequest(async () => {
    const payload = {
      revision: position.revision, url: byId('bga-url').value,
      username: bgaUsername.value, password: bgaPassword.value, rememberPassword: bgaRemember.checked
    };
    bgaPassword.value = '';
    notice('正在读取 BGA 盘面…', 'pending');
    let imported;
    try {
      imported = await (await request('/api/bga/import', payload)).json();
    } finally {
      await refreshBgaLogin().catch(() => {});
    }
    byId('seed').value = imported.seed;
    const hand = imported.position.hand;
    byId('configuration-name').value = 'BGA ' + imported.table + (hand ? ' · 第 ' + hand + ' 手' : ' · 开局选牌');
    await showNewPosition(imported.position);
    notice('已导入 BGA 对局 ' + imported.table + '。', 'success');
  });
});
byId('editor-form').addEventListener('submit', event => event.preventDefault());
byId('roll-dice-form').addEventListener('submit', event => {
  event.preventDefault();
  if (dirty || !currentTree?.roundRoll) return;
  const dice = Array.from(byId('roll-dice').querySelectorAll('select'), input => Number(input.value));
  runWorkspaceRequest(async () => {
    const response = await request('/api/tree/roll', analysisPayload({ path: currentTree.path, dice, options: replyOptions() }));
    showTree(await response.json());
  });
});
stageSelect.addEventListener('change', () => {
  const value = stageSelect.value;
  const stage = { hand: Number(value.replace('garden-', '')), roundEnd: value.startsWith('garden-') };
  const previous = stageSelect.dataset.selected;
  if (!byId('editor-form').reportValidity()) {
    stageSelect.value = previous;
    return;
  }
  runWorkspaceRequest(async () => {
    const response = await request('/api/position/stage', { edits: { ...edits, path: currentTree?.path ?? [] }, stage });
    setEditPosition(await response.json(), stage);
    renderEditor();
    markDirty();
  }, error => {
    stageSelect.value = previous;
    notice(error.message);
  });
});
byId('discard-edits').addEventListener('click', () => {
  notice();
  showPosition(position, false);
  updateControls();
});
byId('apply').addEventListener('click', () => {
  if (byId('editor-form').reportValidity()) changePosition('/api/position', { ...edits, path: currentTree?.path ?? [] });
});
byId('tabs').addEventListener('click', event => {
  if (event.target.dataset.tab === undefined) return;
  tab = event.target.dataset.tab;
  renderEditor();
});
byId('sort').addEventListener('change', () => {
  orderRows();
  updateControls();
});
for (const selector of [ownStrategy, opponentStrategy]) {
  selector.addEventListener('change', async () => {
    await inspectTree(null, []);
    if (!rootSamples) setStatus('idle');
  });
}
byId('tree-root').addEventListener('click', () => inspectTree(null, []));
byId('tree-up').addEventListener('click', () => inspectTree(null, currentTree.parentPath));
byId('reply-review-percent').addEventListener('input', () => updateSearchBudget(false));
for (const id of ['minimum-samples', 'subaction-minimum', 'reply-review-samples', 'hierarchical-search']) {
  byId(id).addEventListener('change', () => {
    updateSearchBudget(false);
    if (replyOptions() && currentTree) inspectTree(null, currentTree.path);
  });
}
byId('start').addEventListener('click', () => runAnalysis('search', { path: currentTree?.path ?? [] }));
byId('comparison').addEventListener('submit', event => {
  event.preventDefault();
  const selected = [...actionRows].filter(([, row]) => row.selected?.checked && !row.closed).map(([id]) => id);
  if (selected.length) compareActions(selected);
});
byId('balance').addEventListener('click', () => compareActions([...actionRows]
  .filter(([, row]) => !row.closed).map(([id]) => id)));

async function compareActions(actions) {
  if (!byId('samples').reportValidity()) return;
  if (!currentTree) await inspectTree(null, []);
  if (currentTree?.kind !== 'decision') return;
  const eligible = new Set(currentTree.actions.filter(action => !action.closed && !action.filteredOut).map(action => action.id));
  const selected = actions.filter(id => eligible.has(id));
  if (!selected.length) {
    notice('所选动作已由 AI 简化，请从搜索候选中选择。');
    return;
  }
  runAnalysis('compare', { actions: selected, samples: byId('samples').valueAsNumber, path: currentTree.path });
}

function analysisPayload(settings) {
  return { revision: position.revision, ownStrategy: ownStrategy.value, opponentStrategy: opponentStrategy.value, ...settings };
}

function searchOptions() {
  return {
    minimumSamples: byId('minimum-samples').valueAsNumber,
    explorationRate: byId('exploration-rate').valueAsNumber / 100,
    replyReviewPercent: byId('reply-review-percent').valueAsNumber,
    replyReviewSamples: byId('reply-review-samples').valueAsNumber,
    hierarchicalSearch: byId('hierarchical-search').checked,
    subactionMinimumSamples: subactionSetting('subaction-minimum'),
    subactionExplorationRate: subactionSetting('subaction-exploration') / 100
  };
}

function subactionSetting(id) {
  const input = byId(id);
  const value = input.valueAsNumber;
  return input.disabled && (!Number.isFinite(value) || !input.validity.valid) ? Number(input.defaultValue) : value;
}

function showTurnReuse() {
  const label = byId('turn-reuse');
  label.hidden = byId('search-budget').hidden || currentTree?.borrowedTurns == null;
  if (!label.hidden) label.textContent = '本次建树或载入后 · 跨分支完整执行 ' + formatter.format(currentTree.borrowedTurns) +
    ' 次 · 本地达到 4 次采样的动作包 ' + formatter.format(currentTree.verifiedTurns) + ' 个' +
    (currentTree.restoredTrials ? ' · 从存档恢复 ' + formatter.format(currentTree.restoredTrials) + ' 个已复验动作包' : '');
}

function updateSearchBudget(held) {
  const hierarchy = byId('hierarchical-search');
  const eligible = ownStrategy.value === 'win-rate' && opponentStrategy.value === 'win-rate';
  const active = eligible && hierarchy.checked && (currentTree?.hand ?? position?.hand ?? 0) <= 16;
  hierarchy.disabled = held || !eligible;
  byId('minimum-label').textContent = active ? '主动作最低样本' : '已展开动作的最低样本';
  byId('exploration-label').textContent = active ? '主动作强制探索（%）' : '强制探索比例（%）';
  byId('subaction-minimum').disabled = byId('subaction-exploration').disabled = held || !active;
  const review = byId('reply-review-percent');
  const label = byId('search-budget');
  label.hidden = !active || !review.validity.valid;
  showTurnReuse();
  if (label.hidden) return;
  const remaining = 100 - review.valueAsNumber;
  const extra = Math.min(35, remaining);
  const discovery = Math.round(extra * 2 / 7);
  label.textContent = '自动搜索预算 · 常规 ' + (remaining - extra) + '% · 应手复查 ' + review.valueAsNumber +
    '% · 最佳路线验证 ' + (extra - discovery) + '% · 新路线探索 ' + discovery + '%';
}

function replyOptions() {
  const minimum = byId('minimum-samples');
  const target = byId('reply-review-samples');
  const sub = byId('subaction-minimum');
  return minimum.validity.valid && target.validity.valid && (sub.disabled || sub.validity.valid) ?
    { minimumSamples: minimum.valueAsNumber, replyReviewSamples: target.valueAsNumber,
      hierarchicalSearch: byId('hierarchical-search').checked, subactionMinimumSamples: subactionSetting('subaction-minimum') } : undefined;
}

function searchOptionInputs() {
  return ['minimum-samples', 'exploration-rate', 'subaction-minimum', 'subaction-exploration',
    'reply-review-percent', 'reply-review-samples'].map(byId);
}

function validateSearchOptions() {
  const inputs = searchOptionInputs().filter(input => !input.disabled);
  if (inputs.every(input => input.validity.valid)) return true;
  document.querySelector('.tree-options').open = true;
  return inputs.every(input => input.reportValidity());
}

async function runAnalysis(mode, settings) {
  if (activeSearch || busy || dirty || !validateSearchOptions()) return;
  analysisMode = mode;
  const job = { id: crypto.randomUUID(), controller: new AbortController(), stopping: false, finished: false };
  const payload = analysisPayload({ id: job.id, ...settings, options: searchOptions() });
  activeSearch = job;
  notice();
  byId('comparison-progress').textContent = comparisonHelp;
  setStatus('running');
  updateControls();
  let progressTimer;
  function waitForProgress() {
    clearTimeout(progressTimer);
    progressTimer = setTimeout(() => {
      if (!job.stopping && !job.finished) setStatus('waiting');
    }, 5000);
  }
  try {
    waitForProgress();
    const response = await request('/api/' + mode, payload, job.controller.signal);
    const reader = response.body.pipeThrough(new TextDecoderStream()).getReader();
    let pending = '';
    while (!job.finished) {
      const { value, done } = await reader.read();
      if (done) throw new Error('分析连接已断开。');
      pending += value;
      const lines = pending.split('\n');
      pending = lines.pop();
      for (const line of lines) {
        const frame = JSON.parse(line);
        job.finished = frame.status !== 'running';
        if (frame.tree) showTree(frame.tree);
        if (frame.target != null) byId('comparison-progress').textContent = '本次追加 ' + formatter.format(frame.completed)
          + ' / ' + formatter.format(frame.target) + ' 个终局样本';
        setStatus(job.stopping && !job.finished ? 'stopping' : frame.status);
        if (frame.error) notice(frame.error);
        if (job.finished) {
          if (!frame.error && currentTree) {
            showTree(await requestTree(currentTree.path));
          }
          break;
        }
        waitForProgress();
      }
    }
  } catch (error) {
    setStatus('error');
    notice(job.controller.signal.aborted ? '未收到停止确认，已断开分析连接。页面保留最后收到的结果。' : error.message);
  } finally {
    clearTimeout(progressTimer);
    clearTimeout(job.stopTimer);
    job.controller.abort();
    activeSearch = undefined;
    scheduleProof(currentTree);
    updateControls();
  }
}
byId('stop').addEventListener('click', async () => {
  const job = activeSearch;
  if (!job || job.stopping || job.finished) return;
  job.stopping = true;
  setStatus('stopping');
  updateControls();
  // Disconnecting the stream also cancels the server job if the stop request stalls.
  job.stopTimer = setTimeout(() => job.controller.abort(), 5000);
  try {
    await request('/api/search/stop', { id: job.id, revision: position.revision }, job.controller.signal);
  } catch {
    job.controller.abort();
  }
});

for (const [id, name] of [option(0, '开局选牌'), ...range(1, 18, i => '第 ' + i + ' 手')]) {
  byId('hand').append(new Option(name, id));
  const round = Math.ceil(id / 6);
  stageSelect.append(new Option((id ? '第 ' + round + ' 轮 · ' : '') + stageLabel(id), id));
  if (id === 6 || id === 12) stageSelect.append(new Option(stageLabel(id, true), 'garden-' + id));
}
busy = true;
updateControls();
try {
  const [catalogResponse, positionResponse] = await Promise.all([request('/api/catalog'), request('/api/position')]);
  catalog = await catalogResponse.json();
  showPosition(await positionResponse.json());
  showTree(await requestTree());
  await refreshBgaLogin(true).catch(() => {});
  configurations = await (await request('/api/configurations')).json();
  showConfigurations();
  const archivesResponse = await fetch('/api/search/archives');
  if (archivesResponse.status !== 404) {
    byId('search-archives').hidden = false;
    if (archivesResponse.ok) {
      searchArchives = await archivesResponse.json();
      showSearchArchives();
    } else {
      searchArchiveStatus('无法读取本机的搜索存档。', 'error');
    }
  }
} catch (error) {
  notice(error.message);
} finally {
  busy = false;
  updateControls();
}
