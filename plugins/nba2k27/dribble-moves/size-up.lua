-- Size-up: flick left and right in rhythm while the button is held.
local trigger = input.trigger()

-- Waits, but stops as soon as the button is released.
local function hold(milliseconds)
    local finish = elapsed() + milliseconds
    while elapsed() < finish and input.down(trigger) do wait(0) end
end

local side = -tuning.get("ball-hand")
output.axis("RightY", 0)
-- Studio stops any script after 60 seconds. End cleanly before that.
while input.down(trigger) and elapsed() < 55000 do
    output.axis("RightX", 100 * side)
    hold(tuning.get("flick-ms"))
    output.axis("RightX", 0)
    hold(tuning.get("gap-ms"))
    side = -side
end
output.clear()
