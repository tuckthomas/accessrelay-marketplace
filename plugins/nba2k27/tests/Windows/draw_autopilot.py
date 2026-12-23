"""Draws an --autopilot-replay report over its recording. For review only.

python draw_autopilot.py clip.mp4 report.json out.mp4
"""
import bisect, json, subprocess, sys
import cv2

COLORS = {"shootMidRange": (90, 255, 90), "moveToMidRange": (255, 80, 255), "getOpen": (255, 200, 60), "defend": (60, 60, 255), "bringUp": (0, 200, 255)}


def main():
    clip, report, output = sys.argv[1:]
    rows = json.load(open(report))
    times = [r["seconds"] for r in rows]
    video = cv2.VideoCapture(clip)
    fps, w, h = video.get(cv2.CAP_PROP_FPS), 1280, 720
    writer = subprocess.Popen(["ffmpeg", "-v", "error", "-y", "-f", "rawvideo", "-pix_fmt", "bgr24", "-s", f"{w}x{h}", "-r", str(fps / 2), "-i", "-",
                               "-threads", "2", "-c:v", "libx264", "-preset", "veryfast", "-crf", "26", "-pix_fmt", "yuv420p", "-movflags", "+faststart", output], stdin=subprocess.PIPE)
    index = 0
    while index / fps <= times[-1]:
        if not video.grab():
            break
        if index % 2 == 0:
            frame = cv2.resize(video.retrieve()[1], (w, h))
            draw(frame, rows[max(0, bisect.bisect_right(times, index / fps) - 1)])
            writer.stdin.write(frame.tobytes())
        index += 1
    writer.stdin.close()
    sys.exit(writer.wait())


def draw(f, row):
    color = COLORS.get(row["choice"], (200, 200, 200))
    left, top, scale = 14, 104, 4.0
    cv2.rectangle(f, (left, 8), (left + 400, 98), (25, 25, 25), -1)
    ball = "you have the ball" if row["mine"] else row["phase"]
    for i, (text, ink) in enumerate(((f"{row['seconds']:.1f}s  {ball}  clock {row['clock']}", (255, 255, 255)), (row["choice"], color),
                                     (row["reason"], (255, 255, 255)), (f"your points {row['points']}   mid-range makes {row['makes']}", (255, 255, 255)))):
        cv2.putText(f, text, (left + 8, 28 + i * 21), 0, .5, ink, 1, cv2.LINE_AA)
    # A map of the half court, with the basket at the top as in the game.
    spot = lambda p: (int(left + (25 + p["across"]) * scale), int(top + (5.25 + p["out"]) * scale))
    cv2.rectangle(f, (left, top), (left + int(50 * scale), top + int(47 * scale)), (35, 35, 35), -1)
    center = spot({"across": 0, "out": 0})
    for feet, ink in ((23.75, (120, 120, 120)), (10, (80, 80, 80))):
        cv2.ellipse(f, center, (int(feet * scale),) * 2, 0, 0, 180, ink, 1)
    for p in row["others"]:
        if p["out"] < 41:
            cv2.circle(f, spot(p), 4, (170, 170, 170), -1)
    me = row["me"]
    if me and me["out"] < 41:
        cv2.circle(f, spot(me), 6, (255, 200, 60), -1)
        if row["move"] and row["choice"] in ("moveToMidRange", "getOpen"):
            cv2.arrowedLine(f, spot(me), spot(row["move"]["target"]), color, 2)


main()
