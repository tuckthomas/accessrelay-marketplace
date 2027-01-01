"""Changes that make color useless as a cue for the ball. Runs on the training device, one clip at a time.

Every change is drawn once per clip and applied to all of its pictures, so recoloring never looks like motion.
Edits on the ball fade out along its round outline, so their edge is not a cue either.
"""
import math

import torch
import torch.nn.functional as F

DEFAULTS = {
    "local": .65, "hueGlobal": .5, "gray": .2, "blur": .25, "erase": .25, "geometry": .9, "flip": .5, "tone": .8,
}
_TO_YIQ = torch.tensor([[.299, .587, .114], [.596, -.274, -.322], [.211, -.523, .312]])


def _draw(generator, low, high):
    return low + (high - low) * torch.rand((), generator=generator).item()


def _chance(generator, share):
    return torch.rand((), generator=generator).item() < share


def _hue(image, angle, saturation=1.):
    """Rotate the hue by any angle. Brightness stays."""
    to = _TO_YIQ.to(image)
    c, s = math.cos(angle) * saturation, math.sin(angle) * saturation
    turn = torch.tensor([[1, 0, 0], [0, c, -s], [0, s, c]], device=image.device, dtype=image.dtype)
    return torch.einsum("ij,tjhw->tihw", torch.linalg.inv(to) @ turn @ to, image)


def _disk(box, height, width, device, spread=1.):
    """1 inside the ball, falling to 0 just outside its outline."""
    left, top, right, bottom = box
    cx, cy, rx, ry = (left + right) / 2, (top + bottom) / 2, max((right - left) / 2 * spread, 1), max((bottom - top) / 2 * spread, 1)
    y = torch.arange(height, device=device, dtype=torch.float32)[:, None] + .5
    x = torch.arange(width, device=device, dtype=torch.float32)[None] + .5
    distance = torch.sqrt(((x - cx) / rx) ** 2 + ((y - cy) / ry) ** 2)
    return ((1.15 - distance) / .3).clamp(0, 1), (x - cx) / rx, (y - cy) / ry


def _skin(clip, boxes, generator):
    """A new ball skin for the whole clip. `boxes` holds one box per picture."""
    kind = int(torch.randint(6, (), generator=generator))
    base = torch.rand(3, generator=generator).to(clip)
    second = torch.rand(3, generator=generator).to(clip)
    angle, turn, frequency = _draw(generator, 0, 2 * math.pi), _draw(generator, 0, math.pi), _draw(generator, 2, 5)
    dark, strength = _draw(generator, .12, .45), _draw(generator, .55, 1)
    noise = torch.randn(1, 1, 8, 8, generator=generator).to(clip)
    out = clip.clone()
    for t, box in enumerate(boxes):
        if box is None:
            continue
        mask, u, v = _disk(box, *clip.shape[-2:], clip.device)
        picture = clip[t]
        light = (picture * _TO_YIQ[0].to(clip)[:, None, None]).sum(0, keepdim=True)
        shade = (light / light[:, mask > .5].mean().clamp(min=.02)).clamp(0, 2) if (mask > .5).any() else light
        if kind == 0:
            new = _hue(picture[None], angle, 1.2)[0]
        elif kind == 1:  # One flat color with the ball's own shading.
            new = base[:, None, None] * shade
        elif kind == 2:  # Panels or stripes in two colors.
            stripe = (torch.sin(frequency * (u * math.cos(turn) + v * math.sin(turn))) > 0).to(clip)
            new = (base[:, None, None] * stripe + second[:, None, None] * (1 - stripe)) * shade
        elif kind == 3:  # Matte black or dark.
            new = picture * dark
        elif kind == 4:  # Noise print.
            print_ = F.interpolate(noise, size=clip.shape[-2:], mode="nearest")[0].tanh()
            new = (base[:, None, None] + .35 * print_) * shade
        else:  # Glowing, with a halo around the outline.
            halo, _, _ = _disk(box, *clip.shape[-2:], clip.device, spread=1.9)
            bright = base / base.max().clamp(min=.2)
            picture = picture + .45 * halo * bright[:, None, None]
            new = (bright[:, None, None] * 1.1 + .2).expand_as(picture)
            out[t] = picture
        weight = mask * strength
        out[t] = out[t] * (1 - weight) + new * weight
    return out


def _streak(clip, boxes, generator):
    """Blur along one direction around the ball, as in a pass or a dribble."""
    length, angle = int(_draw(generator, 3, 9)) | 1, _draw(generator, 0, math.pi)
    kernel = torch.zeros(length, length)
    for k in range(length * 4):
        r = (k / (length * 4 - 1) - .5) * (length - 1)
        kernel[round(length // 2 + r * math.sin(angle)), round(length // 2 + r * math.cos(angle))] = 1
    kernel = (kernel / kernel.sum()).to(clip).expand(3, 1, -1, -1)
    blurred = F.conv2d(F.pad(clip, [length // 2] * 4, mode="replicate"), kernel, groups=3)
    out = clip.clone()
    for t, box in enumerate(boxes):
        if box is not None:
            mask, _, _ = _disk(box, *clip.shape[-2:], clip.device, spread=1 + length / max(box[2] - box[0], 1))
            out[t] = clip[t] * (1 - mask) + blurred[t] * mask
    return out


def _cover(clip, boxes, generator):
    """Hide 20 to 50 percent of the ball behind a piece of the same picture, as a hand or a body does."""
    share, side = _draw(generator, .2, .5), int(torch.randint(4, (), generator=generator))
    dx, dy = _draw(generator, -60, 60), _draw(generator, 15, 60) * (1 if _chance(generator, .5) else -1)
    out, (height, width) = clip.clone(), clip.shape[-2:]
    for t, box in enumerate(boxes):
        if box is None:
            continue
        left, top, right, bottom = box
        if side == 0: right = left + share * (right - left)
        elif side == 1: left = right - share * (right - left)
        elif side == 2: bottom = top + share * (bottom - top)
        else: top = bottom - share * (bottom - top)
        x0, y0, x1, y1 = max(0, round(left)), max(0, round(top)), min(width, round(right)), min(height, round(bottom))
        sx, sy = round(min(max(x0 + dx, 0), width - (x1 - x0))), round(min(max(y0 + dy, 0), height - (y1 - y0)))
        if x1 > x0 and y1 > y0:
            out[t, :, y0:y1, x0:x1] = clip[t, :, sy:sy + y1 - y0, sx:sx + x1 - x0]
    return out


def _move(clip, targets, generator, content):
    """Scale, aspect, position and mirror. Sampling stays nearest-pixel, as in Studio."""
    height, width = clip.shape[-2:]
    scale, aspect = math.exp(_draw(generator, math.log(.75), math.log(1.45))), math.exp(_draw(generator, -.12, .12))
    sx, sy = scale * aspect, scale / aspect
    mirror = -1 if _chance(generator, DEFAULTS["flip"]) else 1
    cw, ch = content
    # The new center of the picture, so that some of it always stays in view.
    fx, fy = _draw(generator, .3, .7) * cw, _draw(generator, .3, .7) * ch
    tx, ty = cw / 2, ch / 2
    y = torch.arange(height, device=clip.device, dtype=torch.float32)[:, None].expand(height, width) + .5
    x = torch.arange(width, device=clip.device, dtype=torch.float32)[None].expand(height, width) + .5
    source_x, source_y = (x - tx) * mirror / sx + fx, (y - ty) / sy + fy
    inside = (source_x >= 0) & (source_x < cw) & (source_y >= 0) & (source_y < ch) & (x < cw) & (y < ch)
    grid = torch.stack((source_x / width * 2 - 1, source_y / height * 2 - 1), -1)[None].expand(len(clip), -1, -1, -1)
    moved = F.grid_sample(clip, grid, mode="nearest", padding_mode="border", align_corners=False)
    moved = torch.where(inside, moved, torch.full_like(moved, 114 / 255))
    def place(box):
        left, top, right, bottom = box
        a, b = (left - fx) * mirror * sx + tx, (right - fx) * mirror * sx + tx
        left, right, top, bottom = min(a, b), max(a, b), (top - fy) * sy + ty, (bottom - fy) * sy + ty
        cx, cy = (left + right) / 2, (top + bottom) / 2
        if not (0 <= cx < cw and 0 <= cy < ch):
            return None
        return [max(left, 0), max(top, 0), min(right, cw), min(bottom, ch)]
    return moved, {name: [[place(box) if box else None for box in track] for track in tracks] for name, tracks in targets.items()}


def _drawn(generator):
    """The look of one drawn ball: any two colors, seams, light from above. Returns a painter for one picture."""
    base, second = (torch.rand(3, generator=generator) * _draw(generator, .2, 1.1) for _ in range(2))
    if _chance(generator, .4):  # The familiar brown and orange, so that it stays familiar.
        base = torch.tensor([.72, .36, .16]) * _draw(generator, .5, 1.2)
    panels, seam, line = _chance(generator, .3), _draw(generator, .04, .09), _draw(generator, .1, .6) if _chance(generator, .85) else 1.6
    turn = torch.linalg.qr(torch.randn(3, 3, generator=generator))[0]
    light = torch.randn(3, generator=generator)
    light = F.normalize(torch.stack((light[0], -light[1].abs() - .5, light[2].abs() + .3)), dim=0)
    ambient, direct, shine, spin = _draw(generator, .25, .6), _draw(generator, .4, .9), _draw(generator, 0, .3), _draw(generator, -.5, .5)

    def paint(u, v, step):
        surface = torch.stack((u, v, (1 - u * u - v * v).clamp(min=0).sqrt()), -1)
        c, s = math.cos(spin * step), math.sin(spin * step)
        p = surface @ (torch.tensor([[1, 0, 0], [0, c, -s], [0, s, c]]) @ turn).to(u)
        color = base.to(u)[:, None, None].expand(3, *u.shape)
        if panels:
            color = torch.where(p[..., 0] > 0, color, second.to(u)[:, None, None])
        seams = (p[..., 0].abs() < seam) | (p[..., 1].abs() < seam) | ((p[..., 2].abs() - .62).abs() < seam)
        color = torch.where(seams, color * line, color)
        shade = (surface @ light.to(u)).clamp(0, 1)
        return (color * (ambient + direct * shade) + shine * shade ** 12).clamp(0, 1)
    return paint


def _cut(donor):
    """A ball cut out of another training picture. The cut-out reaches 1.2 radii from its center. It is drawn a little
    larger than it was, so that the floor behind it stays out."""
    def paint(u, v, step):
        return F.grid_sample(donor[None].to(u), torch.stack((u, v), -1)[None] / 1.35, mode="nearest", padding_mode="border", align_corners=False)[0]
    return paint


def add_balls(clip, targets, generator, content, most, donors=()):
    """Up to `most` extra balls for a small data set, each with its own label. A ball keeps its look and moves along a
    straight line through the clip. It never covers a labeled ball."""
    cw, ch = content
    frames, clip, tracks = len(clip), clip.clone(), list(targets["ball"])
    for _ in range(int(torch.randint(most + 1, (), generator=generator))):
        radius = math.exp(_draw(generator, math.log(2.6), math.log(9)))
        x, y = _draw(generator, radius, cw - radius), _draw(generator, .12 * ch, ch - radius)
        dx, dy = _draw(generator, -14, 14), _draw(generator, -14, 14)
        paint = _cut(donors[int(torch.randint(len(donors), (), generator=generator))]) if donors and _chance(generator, .5) else _drawn(generator)
        track = [[x + dx * k - radius, y + dy * k - radius, x + dx * k + radius, y + dy * k + radius] for k in range(1 - frames, 1)]
        def near(a, b):
            return math.hypot(a[0] + a[2] - b[0] - b[2], a[1] + a[3] - b[1] - b[3]) / 2 < (max(a[2] - a[0], a[3] - a[1]) + max(b[2] - b[0], b[3] - b[1])) * .8 + 2
        if any(near(a, b) for other in tracks for a, b in zip(track, other) if b) or any(near(track[-1], other[-1]) for other in tracks if other[-1]):
            continue
        for k, box in enumerate(track):
            mask, u, v = _disk(box, *clip.shape[-2:], clip.device)
            u, v = torch.broadcast_tensors(u, v)
            clip[k] = clip[k] * (1 - mask) + paint(u, v, k) * mask
        tracks.append(track)
    return clip, {**targets, "ball": tracks}


def augment(clip, targets, generator, content, local=True):
    """clip: [pictures, 3, h, w] from 0 to 1. targets: {"ball"|"rim"|"ignore": [track]}, a track being one box or None
    per picture in model pixels. Only the last picture's boxes are training targets."""
    p = DEFAULTS
    for track in targets["ball"]:
        # A recolored ball that changes back in an unlabeled picture would look like motion.
        if not local or any(box is None for box in track):
            continue
        if _chance(generator, p["local"]): clip = _skin(clip, track, generator)
        if _chance(generator, p["blur"]): clip = _streak(clip, track, generator)
        if _chance(generator, p["erase"]): clip = _cover(clip, track, generator)
    if _chance(generator, p["geometry"]):
        clip, targets = _move(clip, targets, generator, content)
    if _chance(generator, p["gray"]):
        clip = (clip * _TO_YIQ[0].to(clip)[None, :, None, None]).sum(1, keepdim=True).expand(-1, 3, -1, -1)
    elif _chance(generator, p["hueGlobal"]):
        clip = _hue(clip, _draw(generator, 0, 2 * math.pi), _draw(generator, .3, 1.7))
    if _chance(generator, p["tone"]):
        middle = clip.mean()
        clip = ((clip - middle) * _draw(generator, .65, 1.4) + middle) * _draw(generator, .6, 1.4)
        clip = clip.clamp(0, 1) ** _draw(generator, .7, 1.45)
    return clip.clamp(0, 1), targets
