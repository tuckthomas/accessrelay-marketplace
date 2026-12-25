"""Draws a --defense-replay report over its recording: the two followed players, where the plan
wanted to stand, and a simulated defender that followed it. For review only.

python draw_defense.py clip.mp4 report.json out.mp4 start-end [start-end ...]
"""
import json, math, subprocess, sys
import cv2

F, HORIZON, RIM = 1.457, -.10, 10
SIN, COS = .6 / math.hypot(F, .6), F / math.hypot(F, .6)
YOU, THEM, PLAN, BASKET = (255, 200, 60), (60, 60, 255), (255, 80, 255), (90, 255, 90)


def screen(row, p, aspect):
    """The same projection as NbaCourtView.OnScreen."""
    camera, hoop = row["camera"], row["hoop"]
    depth = F * (camera - RIM) / (COS * (hoop["y"] - HORIZON))
    across, out = (hoop["x"] - .5) * aspect * depth / F, (depth - (camera - RIM) * SIN) / COS
    depth = (out - p["out"]) * COS + camera * SIN
    return .5 + (p["across"] + across) * F / (depth * aspect), HORIZON + F * camera / (COS * depth)


def main():
    clip, report, output, *spans = sys.argv[1:]
    rows = json.load(open(report))
    ghosts = {round(g["seconds"], 2): g for g in json.load(open(report[:-5] + ".ghost.json"))}
    video = cv2.VideoCapture(clip)
    fps, w, h = video.get(cv2.CAP_PROP_FPS), 1280, 720
    writer = subprocess.Popen(["ffmpeg", "-v", "error", "-y", "-f", "rawvideo", "-pix_fmt", "bgr24", "-s", f"{w}x{h}", "-r", str(fps / 2), "-i", "-",
                               "-threads", "2", "-c:v", "libx264", "-preset", "veryfast", "-crf", "24", "-pix_fmt", "yuv420p", "-movflags", "+faststart", output], stdin=subprocess.PIPE)
    for span in spans:
        start, end = map(float, span.split("-"))
        video.set(cv2.CAP_PROP_POS_FRAMES, int(start * fps))
        for i in range(int((end - start) * fps)):
            ok, frame = video.read()
            if not ok:
                break
            now = start + i / fps
            row = min(rows, key=lambda r: abs(r["seconds"] - now) + (10 if r["seconds"] > now + .001 else 0))
            frame = cv2.resize(frame, (w, h))
            draw(frame, row, ghosts.get(round(row["seconds"], 2)), w, h)
            writer.stdin.write(frame.tobytes())
    writer.stdin.close()
    sys.exit(writer.wait())


def draw(f, row, ghost, w, h):
    view = row["view"]
    for key, color, name in (("myBox", YOU, "YOU"), ("matchupBox", THEM, "MATCHUP")):
        if box := row[key]:
            x, y = int(box["left"] * w), int(box["top"] * h)
            cv2.rectangle(f, (x, y), (x + int(box["width"] * w), y + int(box["height"] * h)), color, 2)
            cv2.putText(f, name, (x, y - 6), 0, .5, color, 2)
    if ghost and row["hoop"] and row["camera"]:
        x, y = screen(row, ghost["ghost"], w / h)
        x, y = int(x * w), int(y * h)
        cv2.ellipse(f, (x, y), (26, 11), 0, 0, 360, PLAN, 3)
        cv2.line(f, (x, y), (x, y - 70), PLAN, 3)
        cv2.circle(f, (x, y - 80), 10, PLAN, 3)
        cv2.putText(f, "PLAN", (x - 22, y - 96), 0, .5, PLAN, 2)
    # A map of the half court, with the basket at the top as in the game.
    left, top, scale = 14, 40, 4.6
    cv2.rectangle(f, (left, top), (left + int(50 * scale), top + int(47 * scale)), (35, 35, 35), -1)
    spot = lambda p: (int(left + (25 + p["across"]) * scale), int(top + (5.25 + p["out"]) * scale))
    cv2.ellipse(f, spot({"across": 0, "out": 0}), (int(23.75 * scale),) * 2, 0, 22, 158, (120, 120, 120), 1)
    cv2.circle(f, spot({"across": 0, "out": 0}), 5, BASKET, 2)
    for body, color in ((view["me"], YOU), (view["matchup"], THEM)):
        if body and body["at"]["out"] < 41:
            cv2.circle(f, spot(body["at"]), 6, color, -1)
    if ghost and ghost["ghost"]["out"] < 41:
        cv2.circle(f, spot(ghost["ghost"]), 7, PLAN, 2)
    wish = view["wish"]
    if wish:
        cx, cy = left + int(50 * scale) + 50, top + 45
        cv2.circle(f, (cx, cy), 36, (200, 200, 200), 1)
        cv2.arrowedLine(f, (cx, cy), (int(cx + 34 * wish["stickX"]), int(cy - 34 * wish["stickY"])), PLAN, 3)
    front = "" if not ghost else "  plan in front" if ghost["front"] else "  plan beaten"
    cv2.putText(f, f"{row['seconds']:.1f}s  {view['state']}{front}", (14, 30), 0, .65, (0, 255, 255), 2)


main()
