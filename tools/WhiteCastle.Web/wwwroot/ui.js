export const seatNames = ['玩家 1', '玩家 2'];
const dieColors = ['red', 'black', 'white'];

export function element(tag, className, ...content) {
  const node = document.createElement(tag);
  if (className) node.className = className;
  node.append(...content);
  return node;
}

export function artUrl(asset) {
  return '/art/' + asset.replace(/^Bga\//, '') + '.png';
}

export function picture(asset, className = '') {
  const node = element('img', className);
  node.alt = '';
  node.loading = 'lazy';
  if (asset) node.src = artUrl(asset);
  return node;
}

export function diceAsset(color, value) {
  return 'Bga/components/base/dice/' + dieColors[color] + '-' + value;
}
