-- Auto Quick Stop: kill sprint & movement, micro-flick Right Stick opposite travel direction, settle feet.
local steer = input.axis("LeftX")
local dir = tuning.get("ball-hand")
if tuning.get("use-left-stick") == 1 and math.abs(steer) >= 25 then
    dir = steer > 0 and 1 or -1
end

-- Kill sprint and movement momentum immediately.
output.axis("RightTrigger", 0)
output.axis("LeftX", 0)
output.axis("LeftY", 0)

-- Micro-flick opposite the ball/travel direction to trigger the quick-stop animation.
output.axis("RightX", -100 * dir)
output.axis("RightY", 0)
wait(tuning.get("flick-ms"))

-- Center the right stick and keep feet planted for the settle pause.
output.axis("RightX", 0)
local settle = tuning.get("settle-ms")
if settle > 0 then wait(settle) end

output.clear()
