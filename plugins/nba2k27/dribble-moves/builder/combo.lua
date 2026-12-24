-- Combo from the Dribble moves page. Each step is a move and the wait after it, in milliseconds.
local steps = {
    { "crossover", 120 },
    { "behind-back", 120 },
}

-- 1 means the ball is in the right hand, -1 the left. Pushing the left stick picks the side to go to.
local function ball_hand(switches_hands)
    local steer = input.axis("LeftX")
    if tuning.get("use-left-stick") == 1 and math.abs(steer) >= 30 then
        local side = steer > 0 and 1 or -1
        return switches_hands and -side or side
    end
    return tuning.get("ball-hand")
end

-- Stick path for a ball in the right hand, and whether the ball changes hands.
-- A half spin also heads away from the ball, but the ball stays in the same hand.
local moves = {
    ["crossover"] = { { { -70, 70 } }, true },
    ["between-legs"] = { { { -100, 0 } }, true },
    ["behind-back"] = { { { -70, -70 } }, true },
    ["hesitation"] = { { { 100, 0 } }, false },
    ["in-and-out"] = { { { 0, 100 } }, false },
    ["stepback"] = { { { 0, -100 } }, false },
    ["spin"] = { { { 100, 0 }, { 70, -70 }, { 0, -100 }, { -70, -70 }, { -100, 0 } }, true },
    ["half-spin"] = { { { 100, 0 }, { 70, -70 }, { 0, -100 } }, false, true },
}

local flick = tuning.get("flick-ms")
local hand
for i = 1, #steps do
    local path, switches = moves[steps[i][1]][1], moves[steps[i][1]][2]
    hand = hand or ball_hand(switches or moves[steps[i][1]][3])
    for p = 1, #path do
        output.axis("RightX", path[p][1] * hand)
        output.axis("RightY", path[p][2])
        -- A spin's points stay out for at least 20 ms, so a 60 fps game sees every one.
        wait(#path == 1 and flick or math.max(20, flick / 3))
    end
    if switches then hand = -hand end
    if i < #steps then
        output.axis("RightX", 0)
        output.axis("RightY", 0)
        wait(steps[i][2])
    end
end
output.clear()
