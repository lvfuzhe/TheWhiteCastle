const traceArtwork = JSON.parse(document.querySelector("#artwork").textContent);
const components = "Bga/components/base/";
const resourceIcons = ["food", "iron", "pearl", "coin", "seal", "vp", "action-passage-of-time"];

function visual(tag, className, text) {
  const node = document.createElement(tag);
  node.className = className;
  if (text != null) node.textContent = text;
  return node;
}

function assetImage(asset, label) {
  const image = visual("img", "artwork");
  image.alt = label;
  image.draggable = false;
  image.src = traceArtwork[asset];
  return image;
}

function inspectArtwork(label, asset) {
  const dialog = document.querySelector("#art-preview");
  dialog.querySelector("strong").textContent = label;
  dialog.querySelector(".art-preview-content").replaceChildren(assetImage(asset, label));
  dialog.showModal();
}

function boardAsset(asset, label, inspect = true) {
  if (!inspect) return assetImage(asset, label);
  const button = visual("button", "art-button");
  button.type = "button";
  button.title = label + " · 点击放大";
  button.append(assetImage(asset, label));
  button.addEventListener("click", () => inspectArtwork(label, asset));
  return button;
}

function dieAsset(die) {
  return `${components}dice/${catalog.DiceColors[die.color]}-${die.value}`;
}

function pieceAsset(family, player) {
  return `${components}pieces/${family}-${catalog.PlayerColors[player]}`;
}

function positionOnBoard(board, item, x, y, width, height, mark) {
  const marker = visual("div", "board-object" + (mark ? " " + mark : ""));
  marker.style.left = (x / 2250 * 100) + "%";
  marker.style.top = (y / 1150 * 100) + "%";
  marker.style.width = (width / 2250 * 100) + "%";
  marker.style.height = (height / 1150 * 100) + "%";
  marker.append(item);
  board.append(marker);
}

function describeStep(frame, next) {
  const [verb, ...args] = (frame.Turn?.Move ?? "").split(":");
  const [first, second, third] = args.map(Number);
  const placement = verb === "place";
  const active = frame.State.active;
  const choice = frame.Choices.find(option => option.id === frame.Turn?.Move);
  const changedPlayers = frame.State.players.map((player, index) => {
    const updated = next.State.players[index];
    const differences = updated.resources.map((quantity, resource) => quantity - player.resources[resource]);
    const score = next.Scores.find(entry => entry.player === index).total -
      frame.Scores.find(entry => entry.player === index).total;
    return { differences, score };
  });
  const room = verb === "climb" ? second : verb === "audience" ? 0 : -1;
  const castle = verb === "tile" ? first : verb === "effect-tile" ? second :
    verb === "card-row" ? frame.State.tasks[0].arg : -1;
  const row = verb === "tile" ? second : verb === "effect-tile" ? third : verb === "card-row" ? first : -1;
  const garden = verb === "garden" || verb === "round-garden" ? first : -1;
  return {
    active, choice, changedPlayers, room, castle, garden,
    tile: castle < 0 ? -1 : (castle < 3 ? castle * 3 : 9 + (castle - 3) * 2) + row,
    yard: verb === "yard" ? first : -1,
    claim: verb === "favor" || (verb === "climb" && second === 6),
    die: placement ? frame.State.bridge.find(die => die.id === first) : null,
    slot: placement ? second : verb === "domain" ? 8 + active * 3 + first : -1,
    draft: verb === "draft" ? first : -1,
    favor: verb === "favor" ? first : verb === "climb" && second === 6 ? third : undefined
  };
}

function renderStepPreview(target, frame, result, focus) {
  const items = [];
  if (focus.die) {
    const space = frame.State.spaces[focus.slot];
    items.push(boardAsset(dieAsset(focus.die), `${color(focus.die.color)} ${focus.die.value} 点`),
      visual("span", "", "→"), visual("strong", "", space.name));
    if (focus.slot < 5) items.push(boardAsset(catalog.CardArt[frame.State.rooms[focus.slot]], space.name));
  } else if (focus.choice?.asset && traceArtwork[focus.choice.asset]) {
    items.push(boardAsset(focus.choice.asset, frame.Label));
  } else if (focus.yard >= 0) {
    items.push(boardAsset(catalog.YardArt[frame.State.yards[focus.yard]], frame.Label));
  } else if (focus.room >= 0) {
    items.push(boardAsset(pieceAsset("courtier", focus.active), seat(focus.active) + "家臣"));
    if (focus.room > 0 && focus.room < 6)
      items.push(boardAsset(catalog.CardArt[frame.State.rooms[focus.room - 1]], catalog.Rooms[focus.room]));
  }
  for (const [index, player] of focus.changedPlayers.entries()) {
    const deltas = player.differences.flatMap((difference, resource) =>
      difference === 0 ? [] : [resourceChip(resource, difference, true)]);
    if (player.score) deltas.push(visual("span", "score-delta", `估算总分 ${signed(player.score)}`));
    if (deltas.length) {
      const group = visual("span", "step-deltas");
      group.append(visual("strong", "", seat(index)), ...deltas);
      items.push(group);
    }
  }
  if (frame.State.round !== result.State.round) {
    items.push(visual("strong", "", `第 ${frame.State.round} 轮 → 第 ${result.State.round} 轮`));
  }
  target.hidden = items.length === 0;
  target.replaceChildren(...items);
}

function signed(number) {
  return number > 0 ? "+" + number : String(number);
}

function resourceChip(resource, amount, delta = false) {
  const chip = visual("span", "resource-chip" + (delta ? (amount > 0 ? " gain" : " spend") : ""));
  const label = catalog.Resources[resource];
  chip.title = label + " " + (delta ? signed(amount) : amount);
  chip.append(assetImage(components + "icons/" + resourceIcons[resource], label),
    visual("span", "", delta ? signed(amount) : amount));
  return chip;
}

function renderArtwork(state, origin, focus, isAfter) {
  const board = visual("div", "board-art");
  board.append(assetImage("Bga/original/img/twc-main-board", "白鹭城公共棋盘"));

  // Positions follow the 2250 × 1150 artwork used in WhiteCastleApp, WhiteCastleDice and WhiteCastleBoardActions.
  const roomCards = [[1032,846],[1524,846],[2016,846],[1121,601],[1614,601]];
  const publicSlots = [[822.5,837.5],[1312.5,837.5],[1807.5,837.5],[917.5,592.5],
    [1410,592.5],[1875,1082.5],[2072.5,1082.5],[630,1065]];
  const tiles = [[363,309],[363,336],[363,364],[560,309],[560,336],[560,364],[758,309],[758,336],
    [758,364],[402,211],[402,266],[600,210],[600,266],[340,421],[340,447]];
  const trainingTiles = [[752,189],[780,100],[656,100],[709,100]];
  const roomPieces = [[1530,1085],[1155,933],[1647,933],[2139,933],[1250,684],[1742,684],[1325,392]];
  const yards = [[1990,626],[2100,401],[1742,402]];

  for (const [index, id] of state.rooms.entries()) {
    if (!id) continue;
    const [x, y] = roomCards[index];
    const label = `${catalog.Rooms[index + 1]} · ${cardText(id)}`;
    const mark = focus.castle === index || focus.room === index + 1 ? "destination" :
      isAfter && origin.rooms[index] !== id ? "changed" : "";
    positionOnBoard(board, boardAsset(catalog.CardArt[id], label), x, y, 150, 232, mark);
  }

  const daimyo = "Bga/cards/base/daimyo/" + String(state.daimyo).padStart(2, "0") + "-front";
  positionOnBoard(board, boardAsset(daimyo, `大名 #${state.daimyo} · ${catalog.Favors[state.daimyo].join(" / ")}`),
    1147.5, 339, 232, 150, focus.claim ? "destination" : "");
  const wellTiles = ["coin", "resource", "food", "pearl", "iron"];
  [...state.roomColors.map(index => catalog.DiceColors[index]), ...state.well.map(index => wellTiles[index])]
    .forEach((tile, index) => {
      const [x, y] = tiles[index];
      positionOnBoard(board, assetImage(components + "die-tiles/" + tile, tile), x * 2.5, y * 2.5,
        50, 50, index === focus.tile ? "destination" : "");
    });

  for (const [index, id] of state.gardens.entries()) {
    const garden = catalog.Gardens[id];
    const x = index % 2 === 0 ? 370 : 124;
    const y = 408 + Math.floor(index / 2) * 322;
    const label = `花园 ${index + 1} · ${garden.Cost} 粮食 · ${garden.Points} 分 · ${garden.Effect}`;
    positionOnBoard(board, boardAsset(garden.Art, label), x, y, 232, 150, focus.garden === index ? "destination" : "");
    const gardeners = state.players.flatMap((player, seatIndex) => player.gardeners.includes(index)
      ? [{ family: "gardener", seatIndex, count: 1 }] : []);
    if (gardeners.length) {
      positionOnBoard(board, memberStrip(gardeners), x, y + 53, 204, 58);
    }
  }
  for (const [index, id] of state.yards.entries()) {
    const [x, y] = trainingTiles[index];
    positionOnBoard(board, boardAsset(catalog.YardArt[id], `训练场板块 ${index + 1} · ${catalog.Yards[id]}`),
      (x + 23) * 2.5, (y + 17.74) * 2.5, 115, 88.7, focus.yard === index ? "destination" : "");
  }

  function deployed(family, field, location) {
    return state.players.flatMap((player, seatIndex) => {
      const count = player[field].filter((slot, piece) => slot === location &&
        (field !== "courtiers" || location !== 6 ||
          !state.favorOwners.some((owner, favor) => owner === seatIndex && state.favorPieces[favor] === piece))).length;
      return count ? [{ family, seatIndex, count }] : [];
    });
  }
  for (const [index, [x, y]] of roomPieces.entries()) {
    const members = deployed("courtier", "courtiers", index);
    if (members.length || focus.room === index) {
      positionOnBoard(board, memberStrip(members), x, y, index === 6 ? 120 : 92, 64,
        focus.room === index && index !== 6 ? "destination" : "");
    }
  }
  for (const [index, [x, y]] of yards.entries()) {
    const members = deployed("warrior", "warriors", index);
    if (members.length) positionOnBoard(board, memberStrip(members), x, y, 220, 63);
  }
  for (const [index, owner] of state.favorOwners.entries()) {
    if (owner < 0 && focus.favor !== index) continue;
    const markers = owner < 0 ? [] : [{ family: "courtier", seatIndex: owner, count: 1 }];
    positionOnBoard(board, memberStrip(markers), 1147.5 + (index - 1) * 77, 358, 66, 62,
      focus.favor === index ? "destination" : "");
  }

  drawBoardTracks(board, state);
  const justPlaced = isAfter && focus.die && origin.round === state.round;
  for (const [colorIndex, y] of [267.5,586.25,906.25].entries()) {
    const layout = (justPlaced ? origin : state).bridge.filter(die => die.color === colorIndex)
      .sort((a, b) => a.value - b.value || a.id - b.id);
    const singleRight = (justPlaced ? origin : state).rightBridgeMask & (1 << colorIndex);
    for (const [index, die] of layout.entries()) {
      const x = layout.length === 1 ? (singleRight ? 376.25 : 113.75) :
        113.75 + 262.5 * index / (layout.length - 1);
      const selected = focus.die?.id === die.id;
      const mark = selected ? "source" + (justPlaced ? " ghost" : "") : "";
      positionOnBoard(board, renderDie(die), x, y, 66, 66, mark);
    }
  }

  for (const [index, [x, y]] of publicSlots.entries()) {
    const dice = state.spaces[index].dice;
    if (index === focus.slot) {
      positionOnBoard(board, visual("span", "target-ring"), x, y, 103, 103, "destination");
    }
    for (const [depth, die] of dice.entries()) {
      const well = index === 7;
      positionOnBoard(board, renderDie(die), well ? 913 + depth % 4 * 53 : x + depth * 20,
        well ? 1028 + Math.floor(depth / 4) * 36 : y - depth * 20, well ? 43 : 62, well ? 43 : 62,
        isAfter && die.id === focus.die?.id ? "destination" : "");
    }
  }
  return board;
}

function renderDie(die) {
  const label = `${color(die.color)} ${die.value} 点 #${die.id}`;
  const image = assetImage(dieAsset(die), label);
  image.title = label;
  return image;
}

function memberStrip(members) {
  const strip = visual("div", "member-strip");
  const names = { courtier: "家臣", gardener: "园丁", warrior: "武士" };
  for (const { family, seatIndex, count } of members) {
    const token = visual("span", "member-token");
    token.title = `${seat(seatIndex)} ${names[family]} × ${count}`;
    token.append(assetImage(pieceAsset(family, seatIndex), token.title));
    if (count > 1) token.append(visual("b", "", count));
    strip.append(token);
  }
  return strip;
}

function drawBoardTracks(board, state) {
  positionOnBoard(board, assetImage("Bga/original/img/twc-round-marker", "当前轮次"), 2097, 40 + (state.round - 1) * 57.5, 59, 87);
  const orderCenters = [[310,55],[227,97],[145,138],[66,178]];
  for (const [index, player] of state.order.entries()) {
    const [x, y] = orderCenters[index];
    positionOnBoard(board, assetImage(pieceAsset("heron", player), seat(player) + "顺位"), x, y - 22, 72, 65);
  }
  const influenceCenters = [406,494,555,615,675,734,884,944,1004,1064,1125,1280,1340,1400,1461,1604,1664,1725,1786,1846,1906];
  const stacks = influenceCenters.map(() => []);
  state.players.forEach((player, index) => stacks[player.resources[6]].push(index));
  for (const [index, players] of stacks.entries()) {
    players.sort((a, b) => state.players[a].influenceStamp - state.players[b].influenceStamp)
      .forEach((player, depth) => positionOnBoard(board, assetImage(pieceAsset("influence", player), seat(player) + "时间标记"),
        influenceCenters[index], 133 - 14 * depth, 50, 48));
  }
}

function renderPlayerCards(state, frame, assignments, focus) {
  const players = visual("div", "visual-players");
  for (const [index, player] of state.players.entries()) {
    const panel = visual("section", "player-card" + (state.phase !== 3 && index === state.active ? " active" : ""));
    panel.dataset.color = catalog.PlayerColors[index];
    const score = frame.Scores.find(entry => entry.player === index);
    const heading = visual("div", "player-heading");
    heading.append(assetImage(pieceAsset("heron", index), ""), visual("strong", "", seat(index)),
      visual("span", "player-assignment", assignments[index]), visual("b", "player-score", score.total + " 分"));
    const resources = visual("div", "resource-row");
    resources.append(...player.resources.map((quantity, resource) => resourceChip(resource, quantity)));
    const personal = visual("div", "personal");
    if (player.actionCard) personal.append(boardAsset(catalog.CardArt[player.actionCard], cardText(player.actionCard)));
    for (let colorIndex = 0; colorIndex < 3; colorIndex++) {
      const space = state.spaces[8 + index * 3 + colorIndex];
      const domain = visual("span", "domain-slot" + (focus.slot === space.id ? " target" : ""));
      domain.dataset.color = catalog.DiceColors[colorIndex];
      domain.title = space.name;
      domain.append(visual("span", "", color(colorIndex)));
      for (const die of space.dice) domain.append(renderDie(die));
      personal.append(domain);
    }
    panel.append(heading, resources, personal);
    players.append(panel);
  }
  return players;
}

function renderDraft(state, focus) {
  const draft = visual("div", "draft-cards");
  for (const [index, id] of state.draftResources.entries()) {
    if (!id) continue;
    const option = visual("div", "draft-option" + (focus.draft === index ? " target" : ""));
    const resource = "Bga/cards/base/starting-resources/" + String(id).padStart(2, "0") + "-front";
    option.append(visual("strong", "", `组合 ${index + 1}`), boardAsset(resource, catalog.Starting[id]),
      boardAsset(catalog.CardArt[state.draftActions[index]], cardText(state.draftActions[index])));
    draft.append(option);
  }
  return draft;
}
