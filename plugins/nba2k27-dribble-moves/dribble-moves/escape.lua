-- Escape: hold the right trigger, then play the chosen move.
-- 1 means the ball is in the right hand, -1 the left. Pushing the left stick picks the side to go to.
local function ball_hand(switches_hands)
    local steer = input.axis("LeftX")
    if tuning.get("use-left-stick") == 1 and math.abs(steer) >= 30 then
        local side = steer > 0 and 1 or -1
        return switches_hands and -side or side
    end
    return tuning.get("ball-hand")
end

-- Direction for a ball in the right hand, and whether the ball changes hands.
local moves = {
    { -70, 70, true },   -- Crossover
    { 100, 0, false },   -- Hesitation
    { -70, -70, true },  -- Behind the back
}
local move = moves[tuning.get("escape-move")]
local hand = ball_hand(move[3])
output.axis("RightTrigger", 100)
output.axis("RightX", 0)
output.axis("RightY", 0)
wait(40)
output.axis("RightX", move[1] * hand)
output.axis("RightY", move[2])
wait(tuning.get("flick-ms"))
output.clear()
