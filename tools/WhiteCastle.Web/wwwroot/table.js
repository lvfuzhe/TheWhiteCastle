import { diceAsset, element, picture, seatNames } from './ui.js';

const mainSize = [2250, 1150];
const playerSize = [1750, 1145];
const mainCard = [150, 232];
const playerCard = [367, 567];
const tiles = 'Bga/components/base/die-tiles/';
const pieces = 'Bga/components/base/pieces/';
const icons = 'Bga/components/base/icons/';
const cards = 'Bga/cards/base/';
const families = [['courtiers', 'courtier', '家臣'], ['gardeners', 'gardener', '园丁'], ['warriors', 'warrior', '武士']];

// Coordinates in the source artwork, based on the corresponding Unity tabletop slots.
const stations = [[548.333, 558.333], [875, 558.333], [1205, 558.333], [611.667, 395],
  [940, 395], [1250, 721.667], [1381.667, 721.667]].map(([x, y]) => mainPoint(x, y));
const dieTiles = [[363, 309], [363, 336], [363, 364], [560, 309], [560, 336], [560, 364],
  [758, 309], [758, 336], [758, 364], [402, 211], [402, 266], [600, 210], [600, 266],
  [340, 421], [340, 447]].map(([x, y]) => [x * 2.5, y * 2.5]);
const domainY = [283.75, 473.75, 666.25];
const resourceX = [129, 282, 436];
const resourceIcons = ['food', 'iron', 'pearl'];
const influenceX = [406, 494, 555, 615, 675, 734, 884, 944, 1004, 1064, 1125,
  1280, 1340, 1400, 1461, 1604, 1664, 1725, 1786, 1846, 1906];
const roomX = [957, 1449, 1941, 1196, 1689];
const yardXY = [[752, 189], [780, 100], [656, 100], [709, 100]];
const yardNames = ['1 铁训练场', '3 铁训练场', '5 铁训练场 · 左', '5 铁训练场 · 右'];
const daimyoPoint = mainPoint(765, 226);

function mainPoint(x, y) {
  return [x * 1.5, y * 1150 / 767];
}

function place(surface, node, [x, y], [width, height]) {
  const [artWidth, artHeight] = surface.classList.contains('main-board') ? mainSize : playerSize;
  node.style.left = x / artWidth * 100 + '%';
  node.style.top = y / artHeight * 100 + '%';
  node.style.width = width / artWidth * 100 + '%';
  node.style.height = height / artHeight * 100 + '%';
  surface.append(node);
  return node;
}

function token(surface, asset, name, center, size, edit, kind = '') {
  const art = picture(asset, 'token-art');
  const node = element(edit ? 'button' : 'span', 'table-token ' + kind, art);
  node.title = name;
  node.setAttribute('aria-label', name);
  if (edit) {
    node.type = 'button';
    node.setAttribute('aria-controls', 'editor-form');
    node.addEventListener('click', edit);
  } else {
    node.setAttribute('role', 'img');
  }
  return place(surface, node, center, size);
}

function plate(kind, src, alt) {
  const background = element('img', 'board-art');
  Object.assign(background, { src, alt });
  return element('div', 'board-plate ' + kind, background);
}

function countBadge(node, count) {
  node.append(element('span', 'board-count', String(count)));
}

function renderMain(main, catalog, position, edits, editAt, dieToken) {
  const b = edits.board;
  const actionCards = new Map(catalog.cards.map(card => [card.id, card]));
  for (const [index, id] of b.rooms.entries()) {
    const firstFloor = index < 3;
    const [width, height] = mainCard;
    const center = [roomX[index] + width / 2 * (firstFloor ? 1 : -1), (firstFloor ? 730 : 485) + height / 2];
    const card = actionCards.get(id);
    if (card) token(main, card.asset, catalog.spaces[index] + ' · ' + card.label, center, mainCard,
      editAt('board', catalog.spaces[index]), 'board-card');
  }
  const tileNames = ['coin', 'resource', 'food', 'pearl', 'iron'];
  const wellRewards = ['钱币', '任意资源', '粮食', '珍珠', '铁'];
  let tile = 0;
  for (let room = 0; room < b.rooms.length; room++) {
    for (let row = 0; row < (room < 3 ? 3 : 2); row++, tile++) {
      const label = catalog.spaces[room] + '第 ' + (row + 1) + ' 行骰色';
      const color = b.roomColors[tile];
      token(main, tiles + ['red', 'black', 'white'][color], label + ' · ' + catalog.colors[color],
        dieTiles[tile], [50, 50], editAt('board', label));
    }
  }
  b.well.forEach((value, index) => {
    const label = '水井板块 ' + (index + 1);
    token(main, tiles + tileNames[value], label + ' · ' + wellRewards[value], dieTiles[13 + index], [50, 50], editAt('board', label));
  });
  for (const [family, count, center, label] of [
    ['steward', position.table.stewards, [659, 843], '一层房间牌库'],
    ['diplomat', position.table.diplomats, [755, 601], '二层房间牌库']
  ]) {
    if (!count) continue;
    const back = token(main, cards + family + '/shared-back', label + ' · ' + count + ' 张', center, mainCard, null, 'board-card');
    countBadge(back, count);
  }
  const favor = catalog.daimyo.find(card => card.id === b.daimyo);
  if (favor) token(main, favor.asset, '大名牌 · ' + favor.label, daimyoPoint, [232, 150], editAt('board', '大名牌'), 'board-card');

  b.gardens.forEach((id, slot) => {
    const center = [slot % 2 === 0 ? 370 : 124, 408 + Math.floor(slot / 2) * 322];
    const label = catalog.colors[slot >> 1] + '桥 · ' + (slot % 2 === 0 ? '岩石' : '植物');
    const garden = catalog.gardens.find(card => card.id === id);
    token(main, garden.asset, label + ' · ' + garden.label, center, [232, 150], editAt('board', label), 'board-card');
    const occupants = memberLocations(edits, 'gardeners', slot);
    occupants.forEach(({ seat, piece }, index) => {
      const x = center[0] + (slot % 2 === 0 ? 56 : -58) + (index - (occupants.length - 1) / 2) * 21;
      memberToken(main, catalog, editAt, seat, 1, piece, [x, center[1] + 7], [44, 59], '花园 ' + (slot + 1));
    });
  });
  b.yards.forEach((id, slot) => {
    const [x, y] = yardXY[slot];
    const yard = catalog.yards.find(card => card.id === id);
    const label = yardNames[slot];
    token(main, yard.asset, label + ' · ' + yard.label, [(x + 23) * 2.5, (y + 17.736) * 2.5],
      [115, 88.68], editAt('board', label), 'board-card');
    if (slot >= 3) return;
    edits.players.forEach((player, seat) => {
      const warriors = player.warriors.flatMap((yard, piece) => yard === slot ? [piece] : []);
      const center = [(x + 23) * 2.5 + (seat - .5) * 59, (y + 35.47264) * 2.5 - 86];
      warriors.forEach((piece, layer) => {
        const marker = memberToken(main, catalog, editAt, seat, 2, piece, [center[0], center[1] + layer * 8.4], [45, 55], label);
        if (layer > 0 && layer === warriors.length - 1) countBadge(marker, warriors.length);
      });
    });
  });

  const inBridge = position.table.bridgeBeforePlacement;
  for (let color = 0; color < 3; color++) {
    const row = b.dice.filter(die => die.color === color && (inBridge ? inBridge.includes(die.id) : die.space < 0))
      .sort((a, b) => a.value - b.value || a.id - b.id);
    row.forEach((die, index) => {
      if (die.space >= 0) return;
      const left = 75.8333, right = 250.8333;
      const rightEnd = row.length === 1 ? Boolean(b.rightBridgeMask & (1 << color)) : index === row.length - 1;
      const x = row.length === 1 ? (rightEnd ? right : left) : left + (right - left) * index / (row.length - 1);
      dieToken(main, die, mainPoint(x, [178.3333, 390.8333, 604.1667][color]), 55,
        catalog.colors[color] + '桥' + (rightEnd ? '右端' : index === 0 ? '左端' : '中间'), '点数');
    });
  }
  const wellDice = b.dice.filter(die => die.space === 7);
  const wellOrder = [...new Set([...position.table.wellDice, ...wellDice.map(die => die.id)])];
  const wellLayout = wellOrder.flatMap(id => wellDice.find(die => die.id === id) ?? []);
  wellLayout.forEach((die, index) =>
    dieToken(main, die, [913 + index % 4 * 57, 1036 + Math.floor(index / 4) * 47], 39, '水井', '位置'));
  for (const die of b.dice) {
    if (die.space >= 0 && die.space < 7)
      dieToken(main, die, stations[die.space], 55, catalog.spaces[die.space], '位置');
  }
  drawCourtiers(main, catalog, position, edits, editAt);
  drawMarkers(main, catalog, position, edits, editAt);
}

function memberLocations(edits, family, location) {
  return edits.players.flatMap((player, seat) => player[family].flatMap((value, piece) =>
    value === location ? [{ seat, piece }] : []));
}

function memberToken(surface, catalog, editAt, seat, family, piece, center, size, location) {
  const [, art, name] = families[family];
  const label = name + ' ' + (piece + 1);
  return token(surface, pieces + art + '-' + catalog.playerColors[seat],
    seatNames[seat] + ' · ' + label + ' · ' + location, center, size, editAt(String(seat), label), 'board-piece');
}

function drawCourtiers(main, catalog, position, edits, editAt) {
  const rightEdge = [686, 485, 681, 879, 523, 719].map(x => x * 2.5);
  for (let room = 0; room <= 5; room++) {
    const lineup = memberLocations(edits, 'courtiers', room);
    if (!lineup.length) continue;
    const right = rightEdge[room];
    const left = room === 0 ? right - 250 : roomX[room - 1] + (room <= 3 ? mainCard[0] : 0);
    const bottom = (room === 0 ? 452 : room <= 3 ? 381 : 282) * 2.5;
    const cols = Math.min(lineup.length, room === 0 ? 5 : lineup.length > 8 ? 3 : 2);
    const rows = Math.ceil(lineup.length / cols);
    const gap = 4;
    const width = Math.min(37.5, (right - left - 12 - (cols - 1) * gap) / cols);
    const height = Math.min(53, width * 53 / 37.5, ((room === 0 ? 140 : 215) - (rows - 1) * gap) / rows);
    lineup.forEach(({ seat, piece }, i) => {
      const row = Math.floor(i / cols);
      const count = Math.min(cols, lineup.length - row * cols);
      const x = (left + right) / 2 + (i % cols - (count - 1) / 2) * (width + gap);
      memberToken(main, catalog, editAt, seat, 0, piece, [x, bottom - height / 2 - row * (height + gap)],
        [width, height], room === 0 ? '城门' : catalog.spaces[room - 1]);
    });
  }
  const top = memberLocations(edits, 'courtiers', 6);
  const order = [...new Set([...position.table.daimyoCourtiers, ...top.map(({ seat, piece }) => seat * 5 + piece)])];
  let waiting = 0;
  for (const id of order) {
    if (!top.some(({ seat, piece }) => seat * 5 + piece === id)) continue;
    const seat = Math.floor(id / 5), piece = id % 5;
    const slot = edits.board.favors.indexOf(id);
    if (slot >= 0) {
      memberToken(main, catalog, editAt, seat, 0, piece,
        [daimyoPoint[0] + (slot - 1) * 232 / 3, daimyoPoint[1] + 18.75], [61, 61], '大名恩惠 ' + (slot + 1));
    } else {
      memberToken(main, catalog, editAt, seat, 0, piece,
        [1280 + waiting % 6 * 45, 391 - Math.floor(waiting / 6) * 53], [37, 47], '大名房间');
      waiting++;
    }
  }
}

function drawMarkers(main, catalog, position, edits, editAt) {
  const round = token(main, null, '第 ' + position.round + ' 轮', [2096.88, 40 + (position.round - 1) * 57.5], [58.76, 87.5], null, 'round-token');
  round.firstChild.src = '/art/board/round.png';
  const nextRound = position.phase === 'RoundEnd';
  [edits.board.first, 1 - edits.board.first].forEach((seat, index) => {
    token(main, pieces + 'heron-' + catalog.playerColors[seat], seatNames[seat] + ' · ' + (index === 0 ? '先手' : '后手'),
      index === 0 ? [311.5, 15.3] : [228.5, 57.3], [126, 113.4], editAt('board', nextRound ? '下轮先手' : '本轮先手'), 'board-piece');
  });
  const seen = new Set();
  for (const seat of [1 - edits.heronLeader, edits.heronLeader]) {
    const score = edits.players[seat].resources[6];
    if (!Number.isFinite(score)) continue;
    const x = influenceX[Math.max(0, Math.min(20, score))];
    token(main, pieces + 'influence-' + catalog.playerColors[seat], seatNames[seat] + ' · ' + catalog.resources[6] + ' ' + score,
      [x, seen.has(x) ? 119 : 133], [50, 48], editAt(String(seat), catalog.resources[6]), 'board-piece');
    seen.add(x);
  }
}

function renderPlayer(catalog, position, edits, seat, editAt, dieToken) {
  const color = catalog.playerColors[seat];
  const tab = String(seat);
  const player = edits.players[seat];
  const active = position.phase !== 'Finished' && position.active === seat;
  const board = plate('player-board', '/art/components/base/player-boards/' + color + '.png', seatNames[seat] + '个人版图');
  for (const [index, x] of resourceX.entries()) {
    const value = player.resources[index];
    if (!Number.isFinite(value)) continue;
    const label = catalog.resources[index];
    token(board, icons + resourceIcons[index], label + ' ' + value, [x, 933.5 - 80.7 * Math.max(0, Math.min(7, value))],
      [96, 96], editAt(tab, label), 'resource-counter');
  }
  for (let index = 0; index < Math.min(5, player.resources[4]); index++) {
    token(board, icons + 'seal', '大名印 ' + player.resources[4] + ' 枚', [105 + index * 180, 97.5],
      [170, 170], editAt(tab, '大名印'));
  }
  for (const [resource, asset, x] of [[3, 'coin', 982.5], [5, 'vp', 1115]]) {
    const label = catalog.resources[resource];
    const value = player.resources[resource];
    const counter = token(board, icons + asset, label + ' ' + value, [x, 97.5], [125, 125],
      editAt(tab, label), 'stock-counter');
    countBadge(counter, Number.isFinite(value) ? value : '—');
  }
  families.forEach(([key], family) => {
    const reserve = player[key].flatMap((location, piece) => location < 0 ? [piece] : []);
    reserve.forEach((piece, index) => {
      const slot = 5 - reserve.length + index;
      memberToken(board, catalog, editAt, seat, family, piece, [905 + slot * 88, 285 + 190 * family], [92, 108], '个人版图');
    });
  });
  const action = catalog.cards.find(card => card.id === player.actionCard);
  if (action) token(board, action.asset, '行动牌 · ' + action.label, [1535, 475], playerCard, editAt(tab, '行动牌'), 'board-card');
  drawLantern(board, catalog, player, tab, editAt);
  for (const die of edits.board.dice) {
    const row = die.space - 8 - seat * 3;
    if (row >= 0 && row < 3) dieToken(board, die, [671.25, domainY[row]], 133, catalog.spaces[die.space], '位置');
  }

  const name = element('h3', 'clan-name', element('span', 'clan-dot ' + color), seatNames[seat]);
  const header = element('div', 'player-board-heading', name);
  if (active) header.append(element('span', 'clan-turn', '当前行动'));
  return element('section', 'player-board-panel' + (active ? ' active-player' : ''), header, board);
}

function drawLantern(board, catalog, player, tab, editAt) {
  const lantern = [];
  const start = player.startingResource;
  if (start > 0) {
    const reward = start <= 3 ? 'pearl' : start <= 6 ? 'iron' : 'food';
    lantern.push([cards + 'starting-resources/' + reward + '-back', '起始灯笼收益', '起始资源牌']);
    const decree = { 1: 'coin', 4: 'seal', 7: 'vp' }[start];
    if (decree) lantern.push([cards + 'decree/' + decree + '-back', '起始敕令', '起始资源牌']);
  }
  player.lanternCards.forEach((id, index) => {
    const card = catalog.cards.find(item => item.id === id);
    if (card) lantern.push([cards + card.family + '/shared-back', '灯笼牌 ' + (index + 1) + ' · #' + id, '灯笼牌 ' + (index + 1)]);
  });
  const step = Math.min(140, 408 / Math.max(1, lantern.length - 1));
  lantern.forEach(([asset, label, field], index) =>
    token(board, asset, label, [775 + playerCard[1] / 2 + index * step, 960], [playerCard[1], playerCard[0]],
      editAt(tab, field), 'board-card lantern-card'));
}

function renderDraft(catalog, edits, editAt, independent) {
  const section = element('section', 'tabletop-draft', element('h3', '', independent ? '可选起始牌' : '可选起始组合'));
  const list = element('div', 'draft-options');
  function draftCard(record, label) {
    if (!record) return [];
    const button = element('button', 'draft-card', picture(record.asset));
    button.type = 'button';
    button.title = label + ' · ' + record.label;
    button.setAttribute('aria-label', button.title);
    button.addEventListener('click', editAt('board', label));
    return [button];
  }
  if (independent) {
    for (const [ids, cards, label] of [
      [edits.board.draftResources, catalog.starting, '起始资源牌'],
      [edits.board.draftActions, catalog.cards, '起始行动牌']
    ]) {
      list.append(element('div', 'draft-option', ...ids.flatMap((id, index) =>
        draftCard(cards.find(item => item.id === id), label + ' ' + (index + 1)))));
    }
  } else {
    edits.board.draftResources.forEach((id, index) => {
      if (!id) return;
      const prefix = '组合 ' + (index + 1) + ' · ';
      list.append(element('div', 'draft-option',
        ...draftCard(catalog.starting.find(item => item.id === id), prefix + '资源牌'),
        ...draftCard(catalog.cards.find(item => item.id === edits.board.draftActions[index]), prefix + '行动牌')));
    });
  }
  section.append(list);
  return section;
}

export function renderTable(root, catalog, position, edits, openEditor) {
  const editAt = (tab, label) => () => openEditor(tab, label);
  const dieNumbers = new Map();
  for (let color = 0; color < 3; color++) {
    edits.board.dice.filter(die => die.color === color).forEach((die, i) => dieNumbers.set(die.id, i + 1));
  }
  function drawDie(surface, die, [x, y], side, location, field) {
    const label = catalog.colors[die.color] + '骰 ' + dieNumbers.get(die.id);
    const marker = token(surface, diceAsset(die.color, die.value),
      label + ' · ' + die.value + ' 点 · ' + location, [x - side * .112, y - side * .177],
      [side, side], editAt('board', label + field), 'board-die');
    marker.dataset.die = die.id;
    marker.dataset.space = die.space;
  }
  const main = plate('main-board', '/art/board/main.jpg', '姬路城主版图');
  renderMain(main, catalog, position, edits, editAt, drawDie);
  const scroll = element('div', 'main-scroll', main);
  scroll.tabIndex = 0;
  scroll.setAttribute('role', 'region');
  scroll.setAttribute('aria-label', '主版图');
  const scrollLeft = root.querySelector('.main-scroll')?.scrollLeft ?? 0;
  root.replaceChildren(scroll,
    ...(position.phase === 'Draft' ? [renderDraft(catalog, edits, editAt, position.independentDraft)] : []),
    element('div', 'player-boards', ...edits.players.map((_, seat) => renderPlayer(catalog, position, edits, seat, editAt, drawDie))));
  scroll.scrollLeft = scrollLeft;
}
