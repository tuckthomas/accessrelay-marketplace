-- Behind the back: flick down and away from the ball hand.
-- 1 means the ball is in the right hand, -1 the left. Pushing the left stick picks the side to go to.
local function ball_hand(switches_hands)
    local steer = input.axis("LeftX")
    if tuning.get("use-left-stick") == 1 and math.abs(steer) >= 30 then
        local side = steer > 0 and 1 or -1
        return switches_hands and -side or side
    end
    return tuning.get("ball-hand")
end

output.axis("RightX", -70 * ball_hand(true))
output.axis("RightY", -70)
wait(tuning.get("flick-ms"))
output.clear()
