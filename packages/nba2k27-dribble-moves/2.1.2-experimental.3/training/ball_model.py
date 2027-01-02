"""A small detector for small round things, written for this project and trained from nothing.

No outside weights or detection library are used, so the model has no license beyond the add-on's own.
It predicts on a grid of 4 pixels, because the ball is often only 6 pixels wide in a 640-pixel picture.
"""
import torch
import torch.nn as nn
import torch.nn.functional as F

from ball_data import CLASSES, HEIGHT, WIDTH

STRIDE = 4


def _conv(a, b, step=1, size=3):
    return nn.Sequential(nn.Conv2d(a, b, size, step, size // 2, bias=False), nn.BatchNorm2d(b), nn.SiLU(inplace=True))


class _Block(nn.Module):
    def __init__(self, channels):
        super().__init__()
        self.body = nn.Sequential(_conv(channels, channels // 2, size=1), _conv(channels // 2, channels))

    def forward(self, x):
        return x + self.body(x)


class BallNet(nn.Module):
    def __init__(self, frames=1, width=32):
        super().__init__()
        self.frames, self.width = frames, width
        c = [width, width * 2, width * 3, width * 4, width * 6]
        self.stem = _conv(3 * frames, c[0], 2)
        self.down = nn.ModuleList(nn.Sequential(_conv(c[k], c[k + 1], 2), *[_Block(c[k + 1]) for _ in range(n)]) for k, n in enumerate((2, 3, 3, 2)))
        self.side = nn.ModuleList(_conv(channels, c[1], size=1) for channels in c[1:])
        self.mix = nn.ModuleList(_conv(c[1], c[1]) for _ in range(3))
        self.head = nn.Sequential(_conv(c[1], c[1]), _conv(c[1], c[1]))
        self.score, self.box = nn.Conv2d(c[1], len(CLASSES), 1), nn.Conv2d(c[1], 4, 1)
        # Almost every cell is empty. Start from that instead of from one half.
        nn.init.constant_(self.score.bias, -4.6)

    def forward(self, x):
        x = self.stem(x)
        levels = []
        for step, side in zip(self.down, self.side):
            x = step(x)
            levels.append(side(x))
        x = levels[-1]
        for level, mix in zip(levels[-2::-1], self.mix):
            x = mix(level + F.interpolate(x, scale_factor=2., mode="nearest"))
        x = self.head(x)
        return self.score(x), self.box(x)


class ResNet18BallNet(nn.Module):
    """Pretrained BSD-3-Clause ResNet-18 encoder with a 0BSD stride-4 FPN ball/rim head.

    ImageNet normalization happens inside forward() so Studio's ONNX input contract
    (RGB, scale 1/255, padding 114) stays unchanged.
    """
    def __init__(self, frames=1, width=96, pretrained=True):
        super().__init__()
        from torchvision.models import ResNet18_Weights, resnet18

        self.frames, self.width, self.pretrained = frames, width, pretrained
        base = resnet18(weights=ResNet18_Weights.DEFAULT if pretrained else None)
        if frames > 1:
            old = base.conv1
            conv1 = nn.Conv2d(3 * frames, old.out_channels, old.kernel_size, old.stride, old.padding, bias=False)
            with torch.no_grad():
                conv1.weight.zero_()
                conv1.weight[:, -3:, :, :].copy_(old.weight)
            base.conv1 = conv1
        self.stem = nn.Sequential(base.conv1, base.bn1, base.relu, base.maxpool)
        self.layer1, self.layer2, self.layer3, self.layer4 = base.layer1, base.layer2, base.layer3, base.layer4
        self.side = nn.ModuleList(_conv(ch, width, size=1) for ch in (64, 128, 256, 512))
        self.mix = nn.ModuleList(_conv(width, width) for _ in range(3))
        self.head = nn.Sequential(_conv(width, width), _conv(width, width))
        self.score, self.box = nn.Conv2d(width, len(CLASSES), 1), nn.Conv2d(width, 4, 1)
        nn.init.constant_(self.score.bias, -4.6)
        self.register_buffer("mean", torch.tensor([0.485, 0.456, 0.406]).view(1, 1, 3, 1, 1), persistent=False)
        self.register_buffer("std", torch.tensor([0.229, 0.224, 0.225]).view(1, 1, 3, 1, 1), persistent=False)

    def forward(self, x):
        mean, std = self.mean.to(x.dtype), self.std.to(x.dtype)
        b, _, h, w = x.shape
        x = ((x.reshape(b, self.frames, 3, h, w) - mean) / std).reshape(b, 3 * self.frames, h, w)
        s4 = self.layer1(self.stem(x))
        s8 = self.layer2(s4)
        s16 = self.layer3(s8)
        s32 = self.layer4(s16)
        levels = [side(feat) for side, feat in zip(self.side, (s4, s8, s16, s32))]
        out = levels[-1]
        for level, mix in zip(levels[-2::-1], self.mix):
            out = mix(level + F.interpolate(out, scale_factor=2., mode="nearest"))
        out = self.head(out)
        return self.score(out), self.box(out)


def build_model(backbone="ballnet", frames=1, width=32, pretrained=True):
    if backbone == "ballnet":
        return BallNet(frames=frames, width=width)
    if backbone == "resnet18":
        return ResNet18BallNet(frames=frames, width=max(width, 64), pretrained=pretrained)
    raise ValueError(f"Unknown backbone: {backbone}")


def boxes_from(raw, grid):
    """[batch, 4, h, w] left, top, right and bottom distances to centers and sizes in model pixels."""
    sides = F.softplus(raw) * STRIDE
    left, top, right, bottom = sides.unbind(1)
    return torch.stack((grid[0] + (right - left) / 2, grid[1] + (bottom - top) / 2, left + right, top + bottom), 1)


def make_grid(height, width, device=None):
    y, x = torch.meshgrid(torch.arange(height, device=device), torch.arange(width, device=device), indexing="ij")
    return torch.stack((x, y)).float() * STRIDE + STRIDE / 2


class Exported(nn.Module):
    """What Studio runs: [1, 3 * frames, h, w] in, [1, 4 + classes, cells] out. `half` keeps the network in 16 bits.
    Boxes are always computed in 32 bits, because 16 bits cannot hold half a pixel at the right edge."""
    def __init__(self, net, half=False, height=HEIGHT, width=WIDTH):
        super().__init__()
        self.net, self.half_precision = net, half
        self.register_buffer("grid", make_grid(height // STRIDE, width // STRIDE)[None], persistent=False)

    def forward(self, image):
        score, box = self.net(image.half() if self.half_precision else image)
        score, box = score.float().sigmoid(), box.float()
        # Keep one cell per peak. Neighbors describe the same ball.
        score = torch.where(score >= F.max_pool2d(score, 3, 1, 1), score, torch.zeros_like(score))
        return torch.cat((boxes_from(box, self.grid[0]), score), 1).flatten(2)


def targets_for(samples, device, height=HEIGHT // STRIDE, width=WIDTH // STRIDE):
    """samples: one {"ball": [box], "rim": [box], "ignore": [box], "skip": [class]} per picture, corners in model pixels."""
    heat = torch.zeros(len(samples), len(CLASSES), height, width, device=device)
    weight = torch.ones_like(heat)
    goal, near = torch.zeros(len(samples), 4, height, width, device=device), torch.zeros(len(samples), height, width, device=device)
    grid = make_grid(height, width, device)
    for n, sample in enumerate(samples):
        for left, top, right, bottom in sample["ignore"]:
            weight[n, :, (grid[1, :, 0] >= top) & (grid[1, :, 0] <= bottom)] *= 1 - ((grid[0, 0] >= left) & (grid[0, 0] <= right)).float()
        for name in sample["skip"]:
            weight[n, CLASSES.index(name)] = 0
        for c, name in enumerate(CLASSES):
            for left, top, right, bottom in sample[name]:
                cx, cy, w, h = (left + right) / 2, (top + bottom) / 2, right - left, bottom - top
                sx, sy = max(w / 5, STRIDE * .6), max(h / 5, STRIDE * .6)
                # Measure from the cell that holds the center, so that one cell is always exactly 1.
                gx, gy = grid[0, 0, min(int(cx / STRIDE), width - 1)], grid[1, min(int(cy / STRIDE), height - 1), 0]
                bump = torch.exp(-((grid[0] - gx) ** 2 / (2 * sx ** 2) + (grid[1] - gy) ** 2 / (2 * sy ** 2)))
                heat[n, c] = torch.maximum(heat[n, c], bump)
                better = (bump > .4) & (bump > near[n])
                near[n] = torch.where(better, bump, near[n])
                goal[n] = torch.where(better, torch.tensor([cx, cy, w, h], device=device)[:, None, None], goal[n])
    return heat, weight, goal, near


def loss_for(score, box, targets):
    heat, weight, goal, near = targets
    score, box = score.float(), box.float()
    p = score.sigmoid().clamp(1e-5, 1 - 1e-5)
    positive = heat >= .999
    focal = torch.where(positive, -((1 - p) ** 2) * p.log(), -((1 - heat) ** 4) * p ** 2 * (1 - p).log()) * weight
    count = positive.sum().clamp(min=1)
    grid = make_grid(*score.shape[-2:], score.device)
    found = boxes_from(box, grid)
    cells = near > 0
    if not cells.any():
        return focal.sum() / count, score.new_zeros(())
    a, b = found.permute(0, 2, 3, 1)[cells], goal.permute(0, 2, 3, 1)[cells]
    a0, a1, b0, b1 = a[:, :2] - a[:, 2:] / 2, a[:, :2] + a[:, 2:] / 2, b[:, :2] - b[:, 2:] / 2, b[:, :2] + b[:, 2:] / 2
    inside = (torch.minimum(a1, b1) - torch.maximum(a0, b0)).clamp(min=0).prod(1)
    union = a[:, 2:].prod(1) + b[:, 2:].prod(1) - inside
    hull = (torch.maximum(a1, b1) - torch.minimum(a0, b0)).prod(1)
    overlap = inside / union.clamp(min=1e-6) - (hull - union) / hull.clamp(min=1e-6)
    size = b[:, 2:].mean(1, keepdim=True).clamp(min=4)
    share = near[cells]
    each = (1 - overlap) + ((a - b).abs() / size).mean(1)
    return focal.sum() / count, (each * share).sum() / share.sum()


def detections(output, threshold, content, overlap=.5, limit=16):
    """The same decoding as Studio. Returns {class: [(score, box)]} with boxes from 0 to 1 in the full picture."""
    values = output[0] if output.ndim == 3 else output
    result, (cw, ch) = {name: [] for name in CLASSES}, content
    scores = values[4:]
    best = scores.argmax(0)
    top = scores[best, range(scores.shape[1])]
    order = [k for k in (-top).argsort() if top[k] >= threshold]
    kept = 0
    for k in order:
        if kept == limit:
            break
        x, y, w, h = values[:4, k]
        if not (0 <= x <= cw and 0 <= y <= ch):
            continue
        left, top_, right, bottom = max(x - w / 2, 0) / cw, max(y - h / 2, 0) / ch, min(x + w / 2, cw) / cw, min(y + h / 2, ch) / ch
        if right <= left or bottom <= top_:
            continue
        box, name = [float(left), float(top_), float(right - left), float(bottom - top_)], CLASSES[best[k]]
        if any(_iou(box, other) > overlap for _, other in result[name]):
            continue
        result[name].append((float(top[k]), box))
        kept += 1
    return result


def _iou(a, b):
    inside = max(0, min(a[0] + a[2], b[0] + b[2]) - max(a[0], b[0])) * max(0, min(a[1] + a[3], b[1] + b[3]) - max(a[1], b[1]))
    return inside / max(1e-12, a[2] * a[3] + b[2] * b[3] - inside)
