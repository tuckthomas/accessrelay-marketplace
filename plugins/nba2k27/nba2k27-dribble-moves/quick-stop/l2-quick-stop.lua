-- L2 / LT Quick Stop: kill sprint & movement, tap L2 / LT to brake cleanly, settle feet.
output.axis("RightTrigger", 0)
output.axis("LeftX", 0)
output.axis("LeftY", 0)

-- Pulse L2 / LT to cancel dribble momentum and plant feet.
output.axis("LeftTrigger", 100)
wait(tuning.get("l2-tap-ms"))
output.axis("LeftTrigger", 0)

-- Keep feet neutral while the shooter finishes setting up.
local settle = tuning.get("settle-ms")
if settle > 0 then wait(settle) end

output.clear()
