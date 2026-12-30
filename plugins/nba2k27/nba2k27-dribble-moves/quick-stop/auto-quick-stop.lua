-- Snapshot the latest possession estimate once, before moving either stick.
local dir = input.signal("nba2k27-dribble-moves")
if dir == 0 then dir = tuning.get("ball-hand") end

-- Kill sprint and movement momentum immediately.
output.axis("RightTrigger", 0)
output.axis("LeftX", 0)
output.axis("LeftY", 0)

-- Micro-flick opposite the ball hand to trigger the quick-stop animation.
output.axis("RightX", -100 * dir)
output.axis("RightY", 0)
wait(tuning.get("flick-ms"))

-- Center the right stick and keep feet planted for the settle pause.
output.axis("RightX", 0)
local settle = tuning.get("settle-ms")
if settle > 0 then wait(settle) end

output.clear()
