"""Train the bundled CPU models from WhiteCastle.Ai duel-data rows."""

import argparse
import json
from pathlib import Path

import numpy as np
import torch
from torch import nn


def load(path):
    with path.open("rb") as source:
        inputs, outputs = np.fromfile(source, dtype="<i4", count=2)
        row_type = np.dtype([("seed", "<i4"), ("x", "<f4", inputs), ("y", "<f4", outputs)])
        rows = np.fromfile(source, dtype=row_type)
    return rows["seed"], torch.from_numpy(rows["x"].copy()), torch.from_numpy(rows["y"].reshape(-1, outputs).copy())


def train(directory, output, name, hidden, epochs, seed, baseline_dir, initialize):
    groups, features, target = load(directory / (name + ".bin"))
    rng = np.random.default_rng(seed)
    seeds = rng.permutation(np.unique(groups))
    if len(seeds) < 10:
        raise ValueError("At least 10 independent seed groups are needed for validation")
    validation = np.isin(groups, seeds[:len(seeds) // 5])
    train_rows = np.flatnonzero(~validation)
    policy = name == "policy"
    win_value = not policy and target.shape[1] == 2
    torch.manual_seed(seed)
    model = nn.Sequential(nn.Linear(features.shape[1], hidden), nn.ReLU(), nn.Linear(hidden, target.shape[1]))
    baseline = None
    if baseline_dir:
        data = json.loads((baseline_dir / ("duel-" + name + ".json")).read_text(encoding="utf-8"))
        baseline = nn.Sequential(nn.Linear(data["inputs"], data["hidden"]), nn.ReLU(), nn.Linear(data["hidden"], data["outputs"]))
        baseline.load_state_dict({
            "0.weight": torch.tensor(data["firstWeights"]).reshape(data["hidden"], -1),
            "0.bias": torch.tensor(data["firstBias"]),
            "2.weight": torch.tensor(data["lastWeights"]).reshape(data["outputs"], -1),
            "2.bias": torch.tensor(data["lastBias"]),
        })
    if initialize:
        if baseline[-1].out_features == target.shape[1]:
            model.load_state_dict(baseline.state_dict())
        elif win_value and baseline[-1].out_features == 1:
            model[0].load_state_dict(baseline[0].state_dict())
        else:
            raise ValueError("The initialization model has incompatible outputs")
    optimizer = torch.optim.AdamW(model.parameters(), lr=0.0004 if initialize else 0.002, weight_decay=0.003)

    def metrics(prediction):
        labels = target[validation]
        if policy:
            order = prediction.masked_fill(labels < 0, -1e4).argsort(dim=1, descending=True)
            correct = order == labels.argmax(dim=1)[:, None]
            return " ".join(f"recall@{k}={correct[:, :k].any(dim=1).float().mean():.3f}" for k in (1, 2, 3, 5, 8))
        if win_value:
            probability = prediction[:, 0].sigmoid() if prediction.shape[1] == 2 else (prediction[:, 0].clamp(-1, 1) + 1) / 2
            correct = (probability >= 0.5) == labels[:, 0].bool()
            brier = (probability - labels[:, 0]).square().mean()
            hands = (13 + features[validation, 1] * 6).round().int()
            by_hand = []
            for hand in sorted(hands.unique().tolist()):
                selected = hands == hand
                by_hand.append(f"hand{hand}={correct[selected].float().mean():.3f}/{int(selected.sum())}")
            sibling_order = []
            seat_zero = np.flatnonzero(validation) % 2 == 0
            validation_groups = groups[validation]
            for hand in (13, 14):
                for group in np.unique(validation_groups):
                    siblings = np.flatnonzero(seat_zero & (hands.numpy() == hand) & (validation_groups == group))
                    if len(siblings) == 2:
                        first, second = siblings
                        outcome = labels[first, 0] - labels[second, 0]
                        if outcome != 0:
                            sibling_order.append(bool((probability[first] - probability[second]) * outcome > 0))
            sibling_metric = f" sibling_order={np.mean(sibling_order):.3f}/{len(sibling_order)}" if sibling_order else ""
            return f"win_accuracy={correct.float().mean():.3f} brier={brier:.3f} " + " ".join(by_hand) + sibling_metric
        prediction = prediction.clamp(-1, 1)
        return f"mae={(prediction - labels).abs().mean():.3f} sign={(prediction.sign() == labels.sign()).float().mean():.3f}"

    def loss(prediction, labels):
        if policy:
            masked = prediction.masked_fill(labels < 0, -1e4)
            return -(masked.log_softmax(dim=-1) * labels.clamp_min(0)).sum(dim=-1).mean()
        if win_value:
            win = nn.functional.binary_cross_entropy_with_logits(prediction[:, 0], labels[:, 0])
            margin = nn.functional.smooth_l1_loss(prediction[:, 1].tanh(), labels[:, 1], beta=0.25)
            return win + 0.2 * margin
        return nn.functional.smooth_l1_loss(prediction, labels, beta=0.25)

    with torch.no_grad():
        best_loss = loss(model(features[validation]), target[validation]).item() if initialize else float("inf")
    best = {key: value.detach().clone() for key, value in model.state_dict().items()}
    best_epoch = -1
    for epoch in range(epochs):
        for batch in np.array_split(rng.permutation(train_rows), (len(train_rows) + 127) // 128):
            optimizer.zero_grad()
            loss(model(features[batch]), target[batch]).backward()
            optimizer.step()
        with torch.no_grad():
            error = loss(model(features[validation]), target[validation]).item()
        if error < best_loss - 0.0001:
            best_loss, best_epoch = error, epoch
            best = {key: value.detach().clone() for key, value in model.state_dict().items()}
        if epoch - best_epoch >= 24:
            break

    model.load_state_dict(best)
    with torch.no_grad():
        metric = metrics(model(features[validation]))
        if not policy and not win_value:
            siblings, current_score = [], []
            selected = validation & (features[:, 2].numpy() > 0)
            seat_sign = 1 - 2 * (np.flatnonzero(selected) % 2)
            fixed_seat = model(features[selected]).flatten().clamp(-1, 1).numpy() * seat_sign
            actual = target[selected].flatten().numpy() * seat_sign
            player_size = 32
            current = (features[selected, -player_size - 1] - features[selected, -1]).numpy() * seat_sign
            for group in np.unique(groups[selected]):
                pair = np.flatnonzero(groups[selected] == group)
                if len(pair) == 2 and abs(actual[pair[0]] - actual[pair[1]]) >= 0.03:
                    first, second = pair
                    direction = np.sign(actual[first] - actual[second])
                    siblings.append(np.sign(fixed_seat[first] - fixed_seat[second]) == direction)
                    current_score.append(np.sign(current[first] - current[second]) == direction)
            if siblings:
                metric += (f" sibling_order={np.mean(siblings):.3f} current_score_order={np.mean(current_score):.3f}"
                           f" ({len(siblings)} pairs)")
        if baseline is not None:
            print(f"{name} bundled baseline on the same holdout: {metrics(baseline(features[validation]))}", flush=True)
    print(f"{name}: {len(train_rows)} train, {validation.sum()} validation, epoch {best_epoch + 1}, {metric}", flush=True)

    def weights(name):
        return [round(value, 7) for value in best[name].flatten().tolist()]

    artifact = dict(version=2 if win_value else 1, inputs=features.shape[1], hidden=hidden, outputs=target.shape[1],
                    firstWeights=weights("0.weight"), firstBias=weights("0.bias"),
                    lastWeights=weights("2.weight"), lastBias=weights("2.bias"))
    path = output / ("duel-" + name + ".json")
    temporary = path.with_suffix(".tmp")
    temporary.write_bytes((json.dumps(artifact, separators=(",", ":")) + "\n").encode("utf-8"))
    temporary.replace(path)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--data", type=Path, default=Path("Logs/duel-training"))
    parser.add_argument("--out", type=Path, default=Path("assets/Resources/AI"))
    parser.add_argument("--seed", type=int, default=27651)
    parser.add_argument("--baseline", type=Path)
    parser.add_argument("--initialize", action="store_true", help="Fine-tune from --baseline weights")
    parser.add_argument("--value-only", action="store_true")
    args = parser.parse_args()
    if args.initialize and args.baseline is None:
        parser.error("--initialize requires --baseline")
    torch.set_num_threads(2)
    args.out.mkdir(parents=True, exist_ok=True)
    if not args.value_only:
        train(args.data, args.out, "policy", 64, 100, args.seed, args.baseline, args.initialize)
    train(args.data, args.out, "value", 160, 180, args.seed, args.baseline, args.initialize)


if __name__ == "__main__":
    main()
