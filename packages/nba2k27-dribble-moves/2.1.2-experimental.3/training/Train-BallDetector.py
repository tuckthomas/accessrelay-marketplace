#!/usr/bin/env python3
"""Train the ball and rim detector, export it for Studio and prove that the export gives the same answers.

  python Train-BallDetector.py --train <folder> ... --validation <folder> ... --out <new folder> [--epochs 60] [--frames 3]

The result is a candidate. Studio accepts it only through Import detector, and it changes nothing until you choose
Shadow compare or Auto there. The score threshold comes from validation. The test split is refused here.
"""
import argparse
import hashlib
import json
import math
import os
import random
import tempfile
import time
from pathlib import Path

import numpy as np
import torch

import ball_data as data
import ball_metrics as metrics
from ball_augment import DEFAULTS, add_balls, augment
from ball_model import STRIDE, BallNet, Exported, build_model, detections, loss_for, targets_for

MAX_EPOCHS = 200
MODEL_ID = "nba2k27-ball"
TITLE = 1731722945
PARITY = {"fp32Pixels": .05, "fp32Score": .002, "fp16Pixels": 1.0, "fp16Score": .03}


class Samples:
    """Every reviewed picture in memory, at model size."""
    def __init__(self, sessions, frames, reviews):
        self.pictures, self.items, self.sessions, self.content = [], [], [], []
        for s in sessions:
            keep = data.reviewed(s, reviews)
            if not keep:
                continue
            pictures = s.frames()[keep][:, -frames:]
            if pictures.shape[1] < frames:
                raise ValueError(f"{s.id} has only {pictures.shape[1]} pictures per sample")
            self.pictures += list(pictures)
            self.items += [s.items[k] for k in keep]
            self.sessions += [s] * len(keep)
            self.content += [(pictures.shape[3], pictures.shape[2])] * len(keep)
        if not self.items:
            raise ValueError("No reviewed samples. Label them first.")

    def __len__(self):
        return len(self.items)

    def clip(self, k, device):
        # canvas() stacks the colors of all pictures. Augmentation needs them one by one.
        x = torch.from_numpy(data.canvas(self.pictures[k])).to(device)
        return x.reshape(-1, 3, *x.shape[-2:])

    def boxes(self, k):
        w, h = self.content[k]
        def corners(box): return [box[0] * w, box[1] * h, (box[0] + box[2]) * w, (box[1] + box[3]) * h]
        item, count = self.items[k], len(self.pictures[k])
        earlier = item.get("earlierBalls")  # Boxes in the pictures before, oldest first, when someone labeled them.
        def track(n, box):
            past = [corners(e[n]) if e and n < len(e) else None for e in earlier][-(count - 1):] if earlier and count > 1 else [None] * (count - 1)
            return past + [corners(box)]
        targets = {"ball": [track(n, b) for n, b in enumerate(item["balls"])],
                   "rim": [[None] * (count - 1) + [corners(item["rim"])]] if item.get("rim") else [],
                   "ignore": [[None] * (count - 1) + [corners(b)] for b in item.get("ignore", [])]}
        # A hidden ball is somewhere in the picture. Teaching "no ball" there would be wrong. The same holds for an unchecked rim.
        skip = (["ball"] if item["state"] == "hidden" else []) + ([] if item.get("rimChecked") else ["rim"])
        return targets, skip


def cut_outs(samples, device):
    """Every plainly visible training ball with a margin, for add_balls()."""
    result = []
    for k, item in enumerate(samples.items):
        if item["state"] != "visible":
            continue
        picture = samples.clip(k, device)[-1]
        for left, top, right, bottom in (track[-1] for track in samples.boxes(k)[0]["ball"]):
            x, y, reach = (left + right) / 2, (top + bottom) / 2, max(right - left, bottom - top) / 2 * 1.2
            x0, y0, side = round(x - reach), round(y - reach), max(3, round(2 * reach))
            if x0 >= 0 and y0 >= 0 and x0 + side <= picture.shape[2] and y0 + side <= picture.shape[1]:
                result.append(picture[:, y0:y0 + side, x0:x0 + side].clone())
    return result


def newest(targets, skip):
    return {**{name: [track[-1] for track in targets[name] if track[-1]] for name in ("ball", "rim", "ignore")}, "skip": skip}


def predict(model, samples, device, threshold):
    """All detections above a low threshold, decoded as Studio does."""
    model.eval()
    result = []
    with torch.no_grad():
        for k in range(len(samples)):
            x = torch.from_numpy(data.canvas(samples.pictures[k]))[None].to(device)
            result.append(detections(model(x)[0].cpu().numpy(), threshold, samples.content[k])["ball"])
    return result


def score(samples, found, threshold):
    rows = []
    for k, item in enumerate(samples.items):
        rows += metrics.rows_for(samples.sessions[k], [item], [[d for d in found[k] if d[0] >= threshold]], samples.content[k])
    return rows


def choose_threshold(samples, found):
    """The best balance on validation among thresholds that keep false balls within the limit."""
    best = None
    for threshold in np.arange(.1, .91, .05):
        summary = metrics.summarize(score(samples, found, threshold))
        recall, precision = summary["visibleRecall"] or 0, summary["precision"] or 0
        balance = 2 * recall * precision / (recall + precision) if recall + precision else 0
        rate = summary["falseBallsPerThousandEmptyFrames"]
        allowed = rate is None or rate <= metrics.LIMITS["falseBallsPerThousandEmptyFrames"]
        key = (allowed, balance)
        if best is None or key > best[0]:
            best = (key, round(float(threshold), 2), summary)
    return best[1], best[2], best[0][1]


def checkpoint_key(args, sessions, device):
    """Bind to exact inputs and training code independently of the runtime's directory."""
    digest = hashlib.sha256()
    options = {k: getattr(args, k) for k in ("epochs", "batch", "repeat", "rate", "check", "width",
                                             "frames", "seed", "extra_balls", "no_local", "person_only",
                                             "backbone", "no_pretrained")}
    digest.update(json.dumps([MODEL_ID, device.type, options], sort_keys=True).encode())
    paths = [Path(__file__).with_name(n) for n in ("Train-BallDetector.py", "ball_data.py", "ball_metrics.py",
                                                 "ball_model.py", "ball_augment.py")]
    for group in sessions:
        for s in group:
            paths.extend((s.folder / "session.json", s.folder / "labels.json", s.frames_path))
    for path in paths:
        with path.open("rb") as source:
            digest.update(hashlib.file_digest(source, "sha256").digest())
    return digest.hexdigest()


def save_checkpoint(path, key, epoch, step, best, history, net, average, optimizer, schedule, scaler, generator, device):
    # Only plain values and tensors are needed by the restricted PyTorch loader.
    algorithm, keys, position, has_gauss, gauss = np.random.get_state()
    state = {
        "schema": 1, "key": key, "epoch": epoch, "step": step, "best": best, "history": history,
        "net": net.state_dict(), "average": average.state_dict(), "optimizer": optimizer.state_dict(),
        "schedule": schedule.state_dict(), "scaler": scaler.state_dict(), "generator": generator.get_state(),
        "python": random.getstate(), "numpy": (algorithm, keys.tolist(), position, has_gauss, gauss),
        "torch": torch.get_rng_state(), "cuda": torch.cuda.get_rng_state(device) if device.type == "cuda" else None,
    }
    path.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as tmp:
        temporary = Path(tmp.name)
        try:
            torch.save(state, tmp)
            tmp.flush()
            os.fsync(tmp.fileno())
        except BaseException:
            tmp.close()
            temporary.unlink(missing_ok=True)
            raise
    try:
        temporary.replace(path)
    finally:
        temporary.unlink(missing_ok=True)
    print(f"CHECKPOINT {epoch}", flush=True)


def restore_checkpoint(path, key, args, steps, net, average, optimizer, schedule, scaler, generator, device):
    if not path.is_file() or path.stat().st_size > 256 * 1024 ** 2:
        raise ValueError("Missing or oversized training checkpoint.")
    state = torch.load(path, map_location="cpu", weights_only=True)
    if not isinstance(state, dict) or state.get("schema") != 1 or state.get("key") != key:
        raise ValueError("Checkpoint does not match these inputs, scripts or training settings.")
    epoch, step = state["epoch"], state["step"]
    if (type(epoch) is not int or not 1 <= epoch <= args.epochs or step != epoch * (steps // args.epochs)
            or state["schedule"]["last_epoch"] != step or state["schedule"]["total_steps"] != steps):
        raise ValueError("Checkpoint has inconsistent epoch or scheduler progress.")
    checks = [e for e in range(1, epoch + 1) if e % args.check == 0 or e == args.epochs]
    best, history = state["best"], state["history"]
    if ([row["epoch"] for row in history] != checks or bool(checks) != (best is not None)
            or (best is not None and best["epoch"] not in checks)):
        raise ValueError("Checkpoint validation history is incomplete.")
    net.load_state_dict(state["net"])
    average.load_state_dict(state["average"])
    optimizer.load_state_dict(state["optimizer"])
    schedule.load_state_dict(state["schedule"])
    scaler.load_state_dict(state["scaler"])
    generator.set_state(state["generator"])
    random.setstate(state["python"])
    np.random.set_state(state["numpy"])
    torch.set_rng_state(state["torch"])
    if device.type == "cuda":
        torch.cuda.set_rng_state(state["cuda"], device)
    print(f"PROGRESS {100 * epoch // args.epochs} resumed after epoch {epoch}", flush=True)
    return epoch, step, best, history


def train(args, device):
    random.seed(args.seed); np.random.seed(args.seed); torch.manual_seed(args.seed)
    reviews = ("person",) if args.person_only else ("person", "assistant")
    sessions = [data.Session(f) for f in args.train], [data.Session(f) for f in args.validation]
    for chosen, split in zip(sessions, ("train", "validation")):
        if any(s.split != split for s in chosen):
            raise ValueError(f"A folder given for {split} belongs to another split.")
    if {s.game for s in sessions[0]} & {s.game for s in sessions[1]}:
        raise ValueError("Training and validation share a game.")
    training, validation = (Samples(s, args.frames, reviews) for s in sessions)
    pretrained = args.backbone == "resnet18" and not args.no_pretrained
    net = build_model(args.backbone, args.frames, args.width, pretrained=pretrained).to(device)
    average = build_model(args.backbone, args.frames, args.width, pretrained=False).to(device)
    average.load_state_dict(net.state_dict())
    steps = args.epochs * math.ceil(len(training) * args.repeat / args.batch)
    if pretrained:
        backbone_prefixes = ("stem.", "layer1.", "layer2.", "layer3.", "layer4.")
        backbone_params = [p for name, p in net.named_parameters() if name.startswith(backbone_prefixes)]
        head_params = [p for name, p in net.named_parameters() if not name.startswith(backbone_prefixes)]
        optimizer = torch.optim.AdamW(
            [{"params": backbone_params, "lr": 0.25 * args.rate}, {"params": head_params, "lr": args.rate}],
            lr=args.rate, weight_decay=.02,
        )
        schedule = torch.optim.lr_scheduler.OneCycleLR(
            optimizer, [0.25 * args.rate, args.rate], total_steps=steps, pct_start=.1
        )
    else:
        optimizer = torch.optim.AdamW(net.parameters(), lr=args.rate, weight_decay=.02)
        schedule = torch.optim.lr_scheduler.OneCycleLR(optimizer, args.rate, total_steps=steps, pct_start=.1)
    scaler = torch.amp.GradScaler(enabled=device.type == "cuda")
    generator = torch.Generator().manual_seed(args.seed)
    donors = cut_outs(training, device) if args.extra_balls else []
    best, history, step, started = None, [], 0, time.monotonic()
    completed = 0
    key = checkpoint_key(args, sessions, device) if args.checkpoint or args.resume else None
    if args.resume:
        completed, step, best, history = restore_checkpoint(
            args.resume, key, args, steps, net, average, optimizer, schedule, scaler, generator, device)
    for epoch in range(completed + 1, args.epochs + 1):
        net.train()
        order = [int(k) for _ in range(args.repeat) for k in torch.randperm(len(training), generator=generator)]
        total = 0.
        for at in range(0, len(order), args.batch):
            clips, targets = [], []
            for k in order[at:at + args.batch]:
                wanted, skip = training.boxes(k)
                clip = training.clip(k, device)
                if args.extra_balls and "ball" not in skip:
                    clip, wanted = add_balls(clip, wanted, generator, training.content[k], args.extra_balls, donors)
                clip, wanted = augment(clip, wanted, generator, training.content[k], local=not args.no_local)
                clips.append(clip.flatten(0, 1)); targets.append(newest(wanted, skip))
            with torch.autocast(device.type, enabled=device.type == "cuda"):
                output = net(torch.stack(clips))
            a, b = loss_for(*output, targets_for(targets, device))
            optimizer.zero_grad(set_to_none=True)
            scaler.scale(a + 2 * b).backward()
            scaler.unscale_(optimizer)
            torch.nn.utils.clip_grad_norm_(net.parameters(), 10)
            scaler.step(optimizer); scaler.update(); schedule.step()
            step += 1
            keep = min(.998, step / (step + 20))
            with torch.no_grad():
                for old, new in zip(average.state_dict().values(), net.state_dict().values()):
                    old.lerp_(new, 1 - keep) if old.is_floating_point() else old.copy_(new)
            total += (a + 2 * b).item()
        if epoch % args.check == 0 or epoch == args.epochs:
            found = predict(Exported(average).to(device), validation, device, .1)
            threshold, summary, balance = choose_threshold(validation, found)
            history.append({"epoch": epoch, "loss": round(total / math.ceil(len(order) / args.batch), 4), "threshold": threshold, "balance": round(balance, 4), **summary})
            if best is None or balance > best["balance"]:
                best = {"balance": balance, "epoch": epoch, "threshold": threshold, "validation": summary,
                        "state": {k: v.detach().cpu().clone() for k, v in average.state_dict().items()}}
            print(f"PROGRESS {100 * epoch // args.epochs} epoch {epoch} loss {history[-1]['loss']} recall {summary['visibleRecall']} "
                  f"precision {summary['precision']} threshold {threshold} {time.monotonic() - started:.0f}s", flush=True)
        if args.checkpoint:
            save_checkpoint(args.checkpoint, key, epoch, step, best, history, net, average, optimizer, schedule,
                            scaler, generator, device)
    average.load_state_dict(best.pop("state"))
    return average.cpu().eval(), best, history, sessions, training, validation


def export(net, folder, samples, threshold, version, license_, frames, title=TITLE):
    """Fixed-shape FP32 and FP16 files with 32-bit inputs and outputs, checked against PyTorch on real pictures."""
    import copy

    import onnx
    import onnxruntime as ort
    files, report = {}, {}
    inputs = [data.canvas(samples.pictures[k])[None] for k in np.linspace(0, len(samples) - 1, min(12, len(samples))).astype(int)]
    with torch.no_grad():
        golden = [Exported(net)(torch.from_numpy(x)).numpy() for x in inputs]
    for name, half in (("fp32", False), ("fp16", True)):
        part = Exported(copy.deepcopy(net).half() if half else net, half).eval()
        path = folder / f"objects-{name}.onnx"
        torch.onnx.export(part, (torch.zeros(1, 3 * frames, data.HEIGHT, data.WIDTH),), str(path), input_names=["image"], output_names=["objects"], opset_version=17, dynamo=False)
        onnx.checker.check_model(str(path), full_check=True)
        session = ort.InferenceSession(str(path), providers=["CPUExecutionProvider"])
        worst_pixels = worst_score = 0.
        for x, expected in zip(inputs, golden):
            actual = session.run(None, {"image": x})[0]
            if actual.shape != expected.shape or actual.dtype != np.float32 or not np.isfinite(actual).all():
                raise ValueError(f"The {name} export has a wrong or invalid output.")
            # Boxes of empty cells mean nothing. Compare those that could become a detection.
            live = np.maximum(actual[0, 4:].max(0), expected[0, 4:].max(0)) >= .1
            worst_score = max(worst_score, float(np.abs(actual[0, 4:] - expected[0, 4:])[:, live].max(initial=0)))
            worst_pixels = max(worst_pixels, float(np.abs(actual[0, :4] - expected[0, :4])[:, live].max(initial=0)))
        passed = worst_pixels <= PARITY[name + "Pixels"] and worst_score <= PARITY[name + "Score"]
        report[name] = {"pictures": len(inputs), "worstPixels": round(worst_pixels, 4), "worstScore": round(worst_score, 5),
                        "allowedPixels": PARITY[name + "Pixels"], "allowedScore": PARITY[name + "Score"], "passed": passed}
        if not passed:
            raise ValueError(f"The {name} export does not match PyTorch: {report[name]}")
        content = path.read_bytes()
        files[name] = {"file": path.name, "bytes": len(content), "sha256": hashlib.sha256(content).hexdigest()}
    picture = {"width": data.WIDTH, "height": data.HEIGHT, "frames": frames, "scale": 1 / 255, "color": "rgb", "padding": data.PADDING,
               "letterbox": "topLeft", "resize": "nearest"}
    if frames > 1:
        picture |= {"spacingMs": round(1000 / data.RATE, 3), "toleranceMs": 9}
    manifest = {"schemaVersion": 1, "kind": "object-detector", "id": MODEL_ID, "version": version, "license": license_, "xboxTitleId": title,
                "classes": list(data.CLASSES), "input": picture,
                "output": {"layout": "yolo", "scoreThreshold": threshold, "iouThreshold": .5, "maximumObjects": 16, "suppress": True, "stride": STRIDE, "anchors": None},
                "intervalMs": 30, "maximumSkewMs": 34, "maximumAgeMs": 150, "cpuBudgetMs": 30, **files}
    data.write_json(folder / "manifest.json", manifest)
    return manifest, report


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--train", type=Path, nargs="+", required=True)
    parser.add_argument("--validation", type=Path, nargs="+", required=True)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--checkpoint", type=Path, help="Save resumable state after every complete epoch outside --out")
    parser.add_argument("--resume", type=Path, help="Continue from a checkpoint for this exact dataset and schedule")
    parser.add_argument("--epochs", type=int, default=60)
    parser.add_argument("--repeat", type=int, default=1, help="Times each picture is drawn per epoch")
    parser.add_argument("--batch", type=int, default=12)
    parser.add_argument("--rate", type=float, default=2e-3)
    parser.add_argument("--backbone", choices=("ballnet", "resnet18"), default="ballnet")
    parser.add_argument("--no-pretrained", action="store_true", help="Initialize ResNet-18 from random weights instead of ImageNet")
    parser.add_argument("--width", type=int, default=32)
    parser.add_argument("--frames", type=int, choices=(1, 2, 3), default=1)
    parser.add_argument("--check", type=int, default=5, help="Epochs between validation runs")
    parser.add_argument("--seed", type=int, default=7)
    parser.add_argument("--version", default="0.1.0")
    parser.add_argument("--extra-balls", type=int, choices=range(7), default=0, metavar="0-6",
                        help="Most extra balls per picture, drawn or cut out of another training picture. Helps a small data set")
    parser.add_argument("--no-local", action="store_true", help="Leave the ball's own colors alone, for the comparison")
    parser.add_argument("--person-only", action="store_true", help="Use only samples that a person reviewed")
    parser.add_argument("--cpu", action="store_true")
    args = parser.parse_args()
    if args.checkpoint:
        dest = args.checkpoint.resolve()
        if dest.suffix != ".pt" or any(dest.is_relative_to(root.resolve()) for root in [args.out, *args.train, *args.validation]):
            raise ValueError("Use a .pt checkpoint outside the dataset and candidate directories.")
        if dest.exists() and (args.resume is None or args.resume.resolve() != dest):
            raise ValueError("Use a new checkpoint path or specify the same file with --resume.")
    if not 1 <= args.epochs <= MAX_EPOCHS or not 1 <= args.batch <= 64:
        raise ValueError(f"Use 1 to {MAX_EPOCHS} epochs and a batch of 1 to 64.")
    if args.out.exists() and any(args.out.iterdir()):
        raise ValueError("Choose a new --out folder.")
    if not args.cpu and not torch.cuda.is_available():
        raise ValueError("CUDA is not available. Add --cpu for a very slow run on the processor.")
    device = torch.device("cpu" if args.cpu else "cuda")
    net, best, history, sessions, training, validation = train(args, device)
    args.out.mkdir(parents=True, exist_ok=True)
    pretrained = args.backbone == "resnet18" and not args.no_pretrained
    if args.backbone == "resnet18":
        license_ = (
            "BSD-3-Clause. Torchvision ResNet-18 ImageNet weights with 0BSD FPN head."
            if pretrained else "BSD-3-Clause. Torchvision ResNet-18 architecture trained from random weights with 0BSD FPN head."
        )
        arch_name = "ResNet18FPN"
        checkpoint_license = "torchvision ResNet-18 ImageNet (BSD-3-Clause)" if pretrained else "none, trained from random weights"
        head_width = max(args.width, 64)
    else:
        license_ = "0BSD. Own network, trained from random weights. No outside checkpoint."
        arch_name = "BallNet"
        checkpoint_license = "none, trained from random weights"
        head_width = args.width
    manifest, parity = export(net, args.out, validation, best["threshold"], args.version, license_, args.frames)
    torch.save({"state": net.state_dict(), "backbone": args.backbone, "frames": args.frames, "width": head_width}, args.out / "model.pt")
    identity = [[s.id, data.sha256((s.folder / "labels.json").read_bytes()), sorted(s.info["imageSha256"].values())] for part in sessions for s in part]
    reviews = [item["review"] for part in (training, validation) for item in part.items]
    data.write_json(args.out / "training-run.json", {
        "schemaVersion": 1, "status": "candidate", "modelId": f"{MODEL_ID}@{args.version}",
        "datasetSha256": hashlib.sha256(json.dumps(identity, separators=(",", ":")).encode()).hexdigest(),
        "splits": {name: {"sessions": [s.id for s in part], "games": sorted({s.game for s in part}), "samples": len(used), "skins": sorted({s.info["ballSkin"] for s in part})}
                   for name, part, used in (("train", sessions[0], training), ("validation", sessions[1], validation))},
        "reviews": {name: reviews.count(name) for name in data.REVIEWS if reviews.count(name)},
        "unseenSkin": "Held out. This run has no access to the test split. Evaluate-BallDetector.py names it.",
        "augmentation": {**DEFAULTS, "local": 0 if args.no_local else DEFAULTS["local"], "localEdits": not args.no_local, "extraBalls": args.extra_balls},
        "architecture": {"name": arch_name, "backbone": args.backbone, "pretrained": pretrained, "frames": args.frames, "width": head_width, "stride": STRIDE, "parameters": sum(p.numel() for p in net.parameters())},
        "licenses": {"implementation": "0BSD", "checkpoint": checkpoint_license, "pytorch": "BSD-3-Clause", "onnx": "Apache-2.0"},
        "settings": {k: getattr(args, k) for k in ("epochs", "repeat", "batch", "rate", "seed")}, "device": torch.cuda.get_device_name() if device.type == "cuda" else "cpu",
        "best": best, "history": history, "parity": parity, "limits": metrics.LIMITS, "match": metrics.MATCH, "promotionApproved": False})
    print(f"Candidate written to {args.out}. Best validation: epoch {best['epoch']}, {best['validation']}")


if __name__ == "__main__":
    try:
        main()
    except (ValueError, OSError, KeyError) as error:
        raise SystemExit(f"FAILURE {error}")
