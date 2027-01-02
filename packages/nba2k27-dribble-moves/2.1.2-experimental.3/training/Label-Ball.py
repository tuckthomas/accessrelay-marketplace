#!/usr/bin/env python3
"""Check and correct ball labels in a browser on this PC. Nothing leaves the PC.

  python Label-Ball.py --data D:/ball-data [--session theater-01] [--port 8127]

Every action works with a mouse alone or a keyboard alone. One click places the ball, with no dragging.
A picture counts as reviewed by a person only after you choose Save and next on it.
Mark a basketball that a spectator holds as outside the game. Training then neither rewards nor punishes finding it.
"""
import argparse
import json
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from threading import Lock
from urllib.parse import parse_qs, urlparse

import ball_data as data

PAGE = """<!doctype html><html lang="en"><meta charset="utf-8"><title>Ball labels</title>
<style>
body{margin:0;background:#15181d;color:#f1f3f5;font:18px/1.4 system-ui,sans-serif;display:grid;grid-template-columns:1fr 340px;height:100vh}
#stage{position:relative;overflow:hidden;display:flex;align-items:center;justify-content:center}canvas{max-width:100%;max-height:100vh;cursor:crosshair}
aside{padding:16px;overflow:auto;border-left:1px solid #3a4048;display:flex;flex-direction:column;gap:12px}
button{font:inherit;min-height:48px;padding:8px 14px;border-radius:8px;border:1px solid #59616b;background:#262b32;color:inherit;cursor:pointer}
button[aria-pressed=true]{background:#245c9e;border-color:#7ab4f5}button.main{background:#1f7a44;border-color:#5fd08f;font-weight:600}
button:focus-visible{outline:3px solid #ffd43b;outline-offset:2px}.row{display:grid;grid-template-columns:1fr 1fr;gap:8px}h2{font-size:18px;margin:4px 0 0}
#zoom{width:100%;image-rendering:pixelated;border:1px solid #3a4048;border-radius:8px}p{margin:0;color:#c4cbd3}
</style><div id="stage"><canvas id="view" aria-label="Game picture. Click the ball to place its circle."></canvas></div>
<aside><p id="where" role="status"></p><canvas id="zoom" width="300" height="200"></canvas>
<button class="main" id="save">Save and next (Enter)</button><div class="row"><button id="back">Back (Z)</button><button id="skip">Skip (X)</button></div>
<h2>Ball</h2><div class="row" id="state"></div><div class="row"><button id="smaller">Smaller (-)</button><button id="larger">Larger (+)</button></div>
<div class="row"><button id="more" aria-pressed="false">Add another ball (B)</button><button id="aside" aria-pressed="false">Ball outside the game (I)</button></div><button id="clear">Remove all circles (C)</button>
<h2>Hand with the ball</h2><div class="row" id="hand"></div><h2>Rim</h2><div class="row"><button id="rim" aria-pressed="false">Place rim (R)</button><button id="norim">No rim in view (N)</button></div>
<p>Arrow keys move the last circle by one pixel.</p></aside><script>
const $=id=>document.getElementById(id),view=$('view'),ctx=view.getContext('2d'),zoom=$('zoom').getContext('2d');let list=[],at=0,item,image=new Image(),adding=false,aside=false,rimming=false,size=.022;
const states=[['visible','Visible (1)'],['occluded','Partly hidden (2)'],['hidden','Not to be seen (3)'],['none','No ball (4)']],hands=[['left','Left (5)'],['right','Right (6)'],['neither','Neither (7)'],[null,'Not sure (8)']];
const make=(id,choices,key)=>choices.forEach(([value,label])=>{const b=document.createElement('button');b.textContent=label;b.onclick=()=>{item[key]=value;if(key==='state'&&(value==='hidden'||value==='none'))item.balls=[];draw()};b.dataset.value=String(value);$(id).append(b)});
make('state',states,'state');make('hand',hands,'hand');
function draw(){view.width=image.naturalWidth;view.height=image.naturalHeight;ctx.drawImage(image,0,0);ctx.lineWidth=3;
 const ring=(b,color)=>{ctx.strokeStyle=color;ctx.beginPath();ctx.ellipse((b[0]+b[2]/2)*view.width,(b[1]+b[3]/2)*view.height,b[2]/2*view.width+2,b[3]/2*view.height+2,0,0,7);ctx.stroke()};
 item.balls.forEach(b=>ring(b,'#4dff88'));(item.ignore||[]).forEach(b=>ring(b,'#ffb347'));if(item.rim)ring(item.rim,'#5cc8ff');
 for(const [id,key] of [['state','state'],['hand','hand']])for(const b of $(id).children)b.setAttribute('aria-pressed',b.dataset.value===String(item[key]));
 $('more').setAttribute('aria-pressed',adding);$('aside').setAttribute('aria-pressed',aside);$('rim').setAttribute('aria-pressed',rimming);
 $('where').textContent=`${at+1} of ${list.length} · ${list[at].session} · ${list.filter(x=>x.review==='person').length} reviewed by you`;
 const b=item.balls.at(-1)||[.5,.5,0,0],cx=(b[0]+b[2]/2)*view.width,cy=(b[1]+b[3]/2)*view.height;zoom.imageSmoothingEnabled=false;zoom.fillRect(0,0,300,200);zoom.drawImage(view,cx-50,cy-33,100,66,0,0,300,200)}
async function show(){const x=list[at];item=structuredClone(await(await fetch(`/item?session=${encodeURIComponent(x.session)}&i=${x.i}`)).json());item.balls??=[];if(item.balls[0])size=item.balls[0][3];adding=aside=rimming=false;image=new Image();image.onload=draw;image.src=`/picture?session=${encodeURIComponent(x.session)}&i=${x.i}`}
const step=n=>{at=Math.max(0,Math.min(list.length-1,at+n));show()};
const place=(x,y)=>{if(rimming){const w=.024;item.rim=[x-w/2,y-w*.2,w,w*.4];rimming=false}else{const h=size,w=h*view.height/view.width,b=[Math.max(0,x-w/2),Math.max(0,y-h/2),w,h];if(aside){item.ignore=[...(item.ignore||[]),b];aside=false;draw();return}item.balls=adding?[...item.balls,b]:[b];if(item.state==='hidden'||item.state==='none')item.state='visible'}draw()};
view.onclick=e=>{const r=view.getBoundingClientRect();place((e.clientX-r.left)/r.width,(e.clientY-r.top)/r.height)};
const grow=f=>{const b=item.balls.at(-1);if(b){const x=b[0]+b[2]/2,y=b[1]+b[3]/2;b[2]*=f;b[3]*=f;b[0]=x-b[2]/2;b[1]=y-b[3]/2;size=b[3];draw()}};
const nudge=(x,y)=>{const b=item.balls.at(-1);if(b){b[0]=Math.max(0,b[0]+x/view.width);b[1]=Math.max(0,b[1]+y/view.height);draw()}};
async function save(){const x=list[at],r=await fetch('/save',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({session:x.session,item})});if(!r.ok){$('where').textContent=await r.text();return}x.review='person';step(1)}
const act={save,back:()=>step(-1),skip:()=>step(1),smaller:()=>grow(1/1.08),larger:()=>grow(1.08),more:()=>{adding=!adding;draw()},aside:()=>{aside=!aside;draw()},clear:()=>{item.balls=[];item.ignore=[];item.state='hidden';draw()},rim:()=>{rimming=!rimming;draw()},norim:()=>{item.rim=null;draw()}};
for(const id in act)$(id).onclick=act[id];
const keys={Enter:'save',z:'back',x:'skip','-':'smaller','+':'larger','=':'larger',b:'more',i:'aside',c:'clear',r:'rim',n:'norim'};
onkeydown=e=>{if(e.target.tagName==='BUTTON'&&(e.key==='Enter'||e.key===' '))return;const n=+e.key;if(n>=1&&n<=4)$('state').children[n-1].click();else if(n>=5&&n<=8)$('hand').children[n-5].click();else if(keys[e.key])act[keys[e.key]]();
 else if(e.key.startsWith('Arrow')){const d={ArrowLeft:[-1,0],ArrowRight:[1,0],ArrowUp:[0,-1],ArrowDown:[0,1]}[e.key];nudge(...d);e.preventDefault()}};
fetch('/list').then(r=>r.json()).then(x=>{list=x;at=Math.max(0,list.findIndex(v=>v.review!=='person'));show()});
</script></html>"""


class Labels:
    """The labels of every session, saved one picture at a time."""
    def __init__(self, root, only=None):
        self.root, self.lock = Path(root), Lock()
        self.sessions = {s.id: s for part in ("sessions", "test") for s in data.find_sessions(self.root / part) if not only or s.id == only}
        if not self.sessions:
            raise ValueError("No sessions to label. Run Collect-BallFrames.py first.")

    def listing(self):
        # Pictures without a first guess come first. They hold the balls that the old search misses.
        rows = [{"session": s.id, "i": item["i"], "review": item["review"], "guess": bool(item["balls"])} for s in self.sessions.values() for item in s.items]
        return sorted(rows, key=lambda r: (r["review"] == "person", r["guess"], r["session"], r["i"]))

    def find(self, session, i):
        return next(item for item in self.sessions[session].items if item["i"] == i)

    def picture(self, session, i):
        self.find(session, i)
        return (self.root / "review" / session / f"{i:06}.jpg").read_bytes()

    def save(self, session, changed):
        with self.lock:
            target = self.sessions[session]
            current = self.find(session, changed["i"])
            new = {**current, **{k: changed.get(k) for k in ("state", "balls", "rim", "hand")}, "ignore": changed.get("ignore") or [], "rimChecked": True, "review": "person"}
            if new["balls"] != current.get("balls"):
                new.pop("earlierBalls", None)  # They belong to the boxes that were here before.
            labels = {**target.labels, "frames": [new if item is current else item for item in target.items]}
            data.check_session(target.info, labels)
            data.write_json(target.folder / "labels.json", labels)
            target.labels, target.items = labels, labels["frames"]


def handler(labels, port):
    class Handler(BaseHTTPRequestHandler):
        def reply(self, body, kind="application/json", status=200):
            body = body if isinstance(body, bytes) else body.encode()
            self.send_response(status)
            for key, value in (("Content-Type", kind), ("Content-Length", str(len(body))), ("Cache-Control", "no-store")):
                self.send_header(key, value)
            self.end_headers()
            self.wfile.write(body)

        def local(self):
            # Another website must not reach the labels through this browser.
            ok = self.headers.get("Host") in (f"127.0.0.1:{port}", f"localhost:{port}")
            if not ok:
                self.reply("Open this page on this PC.", "text/plain", 403)
            return ok

        def do_GET(self):
            if not self.local():
                return
            url = urlparse(self.path)
            query = {k: v[0] for k, v in parse_qs(url.query).items()}
            try:
                if url.path == "/": self.reply(PAGE, "text/html; charset=utf-8")
                elif url.path == "/list": self.reply(json.dumps(labels.listing()))
                elif url.path == "/item": self.reply(json.dumps(labels.find(query["session"], int(query["i"]))))
                elif url.path == "/picture": self.reply(labels.picture(query["session"], int(query["i"])), "image/jpeg")
                else: self.reply("Not found", "text/plain", 404)
            except (KeyError, StopIteration, ValueError, OSError):
                self.reply("Not found", "text/plain", 404)

        def do_POST(self):
            if not self.local():
                return
            length = int(self.headers.get("Content-Length", 0))
            if self.path != "/save" or self.headers.get("Content-Type") != "application/json" or not 0 < length <= 65536:
                return self.reply("Not supported", "text/plain", 400)
            try:
                body = json.loads(self.rfile.read(length))
                labels.save(body["session"], body["item"])
                self.reply("{}")
            except (KeyError, StopIteration, TypeError, ValueError) as error:
                self.reply(f"Not saved: {error}", "text/plain", 400)

        def log_message(self, *_):
            pass
    return Handler


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--data", type=Path, required=True)
    parser.add_argument("--session")
    parser.add_argument("--port", type=int, default=8127)
    args = parser.parse_args()
    server = ThreadingHTTPServer(("127.0.0.1", args.port), handler(Labels(args.data, args.session), args.port))
    print(f"Open http://127.0.0.1:{args.port}/ in a browser. Press Ctrl+C here to stop.")
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        pass


if __name__ == "__main__":
    try:
        main()
    except (ValueError, OSError) as error:
        raise SystemExit(f"FAILURE {error}")
