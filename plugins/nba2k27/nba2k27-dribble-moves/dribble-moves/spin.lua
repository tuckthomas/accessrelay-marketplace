-- Spin: rotate from the ball hand around the player's back.
-- 1 means the ball is in the right hand, -1 the left. Pushing the left stick picks the side to go to.
local function ball_hand(switches_hands)
    local steer = input.axis("LeftX")
    if tuning.get("use-left-stick") == 1 and math.abs(steer) >= 30 then
        local side = steer > 0 and 1 or -1
        return switches_hands and -side or side
    end
    return tuning.get("ball-hand")
end

local hand = ball_hand(true)
-- Each point stays out for at least 20 ms, so a 60 fps game sees every one.
local step = math.max(20, tuning.get("flick-ms") / 3)
local path = { { 100, 0 }, { 70, -70 }, { 0, -100 }, { -70, -70 }, { -100, 0 } }
for i = 1, #path do
    output.axis("RightX", path[i][1] * hand)
    output.axis("RightY", path[i][2])
    wait(step)
end
output.clear()
