export const comboSource = "-- Combo from the Dribble moves page. Each step is a move and the wait after it, in milliseconds.\nlocal steps = {\n    { \"crossover\", 120 },\n    { \"behind-back\", 120 },\n}\n\n-- 1 means the ball is in the right hand, -1 the left. Pushing the left stick picks the side to go to.\nlocal function ball_hand(switches_hands)\n    local steer = input.axis(\"LeftX\")\n    if tuning.get(\"use-left-stick\") == 1 and math.abs(steer) >= 30 then\n        local side = steer > 0 and 1 or -1\n        return switches_hands and -side or side\n    end\n    return tuning.get(\"ball-hand\")\nend\n\n-- Stick path for a ball in the right hand, and whether the ball changes hands.\n-- A half spin also heads away from the ball, but the ball stays in the same hand.\nlocal moves = {\n    [\"crossover\"] = { { { -70, 70 } }, true },\n    [\"between-legs\"] = { { { -100, 0 } }, true },\n    [\"behind-back\"] = { { { -70, -70 } }, true },\n    [\"hesitation\"] = { { { 100, 0 } }, false },\n    [\"in-and-out\"] = { { { 0, 100 } }, false },\n    [\"stepback\"] = { { { 0, -100 } }, false },\n    [\"spin\"] = { { { 100, 0 }, { 70, -70 }, { 0, -100 }, { -70, -70 }, { -100, 0 } }, true },\n    [\"half-spin\"] = { { { 100, 0 }, { 70, -70 }, { 0, -100 } }, false, true },\n}\n\nlocal flick = tuning.get(\"flick-ms\")\nlocal hand\nfor i = 1, #steps do\n    local path, switches = moves[steps[i][1]][1], moves[steps[i][1]][2]\n    hand = hand or ball_hand(switches or moves[steps[i][1]][3])\n    for p = 1, #path do\n        output.axis(\"RightX\", path[p][1] * hand)\n        output.axis(\"RightY\", path[p][2])\n        -- A spin's points stay out for at least 20 ms, so a 60 fps game sees every one.\n        wait(#path == 1 and flick or math.max(20, flick / 3))\n    end\n    if switches then hand = -hand end\n    if i < #steps then\n        output.axis(\"RightX\", 0)\n        output.axis(\"RightY\", 0)\n        wait(steps[i][2])\n    end\nend\noutput.clear()\n";
export const moves = [
  {
    "file": "crossover",
    "id": "1c1140f7-5f5e-2b24-f050-9c9ca81b6240",
    "label": "Crossover",
    "hint": "Front crossover to the other hand",
    "combo": true,
    "source": "-- Front crossover: flick up and away from the ball hand.\n-- 1 means the ball is in the right hand, -1 the left. Pushing the left stick picks the side to go to.\nlocal function ball_hand(switches_hands)\n    local steer = input.axis(\"LeftX\")\n    if tuning.get(\"use-left-stick\") == 1 and math.abs(steer) >= 30 then\n        local side = steer > 0 and 1 or -1\n        return switches_hands and -side or side\n    end\n    return tuning.get(\"ball-hand\")\nend\n\noutput.axis(\"RightX\", -70 * ball_hand(true))\noutput.axis(\"RightY\", 70)\nwait(tuning.get(\"flick-ms\"))\noutput.clear()\n"
  },
  {
    "file": "between-legs",
    "id": "52ebcd85-b572-4bb9-bab9-0f1145c23926",
    "label": "Between the legs",
    "hint": "Crosses over between the legs",
    "combo": true,
    "source": "-- Between the legs: flick away from the ball hand.\n-- 1 means the ball is in the right hand, -1 the left. Pushing the left stick picks the side to go to.\nlocal function ball_hand(switches_hands)\n    local steer = input.axis(\"LeftX\")\n    if tuning.get(\"use-left-stick\") == 1 and math.abs(steer) >= 30 then\n        local side = steer > 0 and 1 or -1\n        return switches_hands and -side or side\n    end\n    return tuning.get(\"ball-hand\")\nend\n\noutput.axis(\"RightX\", -100 * ball_hand(true))\noutput.axis(\"RightY\", 0)\nwait(tuning.get(\"flick-ms\"))\noutput.clear()\n"
  },
  {
    "file": "behind-back",
    "id": "bc13283f-5a4f-bc5c-4a73-6e74c7f00341",
    "label": "Behind the back",
    "hint": "Crosses over behind the back",
    "combo": true,
    "source": "-- Behind the back: flick down and away from the ball hand.\n-- 1 means the ball is in the right hand, -1 the left. Pushing the left stick picks the side to go to.\nlocal function ball_hand(switches_hands)\n    local steer = input.axis(\"LeftX\")\n    if tuning.get(\"use-left-stick\") == 1 and math.abs(steer) >= 30 then\n        local side = steer > 0 and 1 or -1\n        return switches_hands and -side or side\n    end\n    return tuning.get(\"ball-hand\")\nend\n\noutput.axis(\"RightX\", -70 * ball_hand(true))\noutput.axis(\"RightY\", -70)\nwait(tuning.get(\"flick-ms\"))\noutput.clear()\n"
  },
  {
    "file": "hesitation",
    "id": "2c1af62d-daf7-3839-7473-c692222b2121",
    "label": "Hesitation",
    "hint": "Fakes toward the ball hand",
    "combo": true,
    "source": "-- Hesitation: flick toward the ball hand.\n-- 1 means the ball is in the right hand, -1 the left. Pushing the left stick picks the side to go to.\nlocal function ball_hand(switches_hands)\n    local steer = input.axis(\"LeftX\")\n    if tuning.get(\"use-left-stick\") == 1 and math.abs(steer) >= 30 then\n        local side = steer > 0 and 1 or -1\n        return switches_hands and -side or side\n    end\n    return tuning.get(\"ball-hand\")\nend\n\noutput.axis(\"RightX\", 100 * ball_hand(false))\noutput.axis(\"RightY\", 0)\nwait(tuning.get(\"flick-ms\"))\noutput.clear()\n"
  },
  {
    "file": "in-and-out",
    "id": "4e83a440-9555-4ec6-b322-82a7ed426c42",
    "label": "In and out",
    "hint": "Quick in and out, same hand",
    "combo": true,
    "source": "-- In and out: push up and release quickly.\noutput.axis(\"RightX\", 0)\noutput.axis(\"RightY\", 100)\nwait(tuning.get(\"flick-ms\"))\noutput.clear()\n"
  },
  {
    "file": "stepback",
    "id": "a17c1b44-4e31-3d32-b5c9-795308d6387a",
    "label": "Stepback",
    "hint": "Steps back while you drive",
    "combo": true,
    "source": "-- Stepback: flick down while driving. Keep steering with the left stick.\noutput.axis(\"RightX\", 0)\noutput.axis(\"RightY\", -100)\nwait(tuning.get(\"flick-ms\"))\noutput.clear()\n"
  },
  {
    "file": "spin",
    "id": "a888e35d-4a56-d733-1dd7-5a7163721679",
    "label": "Spin",
    "hint": "Full spin to the other hand",
    "combo": true,
    "source": "-- Spin: rotate from the ball hand around the player's back.\n-- 1 means the ball is in the right hand, -1 the left. Pushing the left stick picks the side to go to.\nlocal function ball_hand(switches_hands)\n    local steer = input.axis(\"LeftX\")\n    if tuning.get(\"use-left-stick\") == 1 and math.abs(steer) >= 30 then\n        local side = steer > 0 and 1 or -1\n        return switches_hands and -side or side\n    end\n    return tuning.get(\"ball-hand\")\nend\n\nlocal hand = ball_hand(true)\n-- Each point stays out for at least 20 ms, so a 60 fps game sees every one.\nlocal step = math.max(20, tuning.get(\"flick-ms\") / 3)\nlocal path = { { 100, 0 }, { 70, -70 }, { 0, -100 }, { -70, -70 }, { -100, 0 } }\nfor i = 1, #path do\n    output.axis(\"RightX\", path[i][1] * hand)\n    output.axis(\"RightY\", path[i][2])\n    wait(step)\nend\noutput.clear()\n"
  },
  {
    "file": "half-spin",
    "id": "06b784b8-af43-7c97-e205-4fd5b27574b6",
    "label": "Half spin",
    "hint": "Starts a spin, then pulls out of it",
    "combo": true,
    "source": "-- Half spin: start the same rotation and release early.\n-- 1 means the ball is in the right hand, -1 the left. Pushing the left stick picks the side to go to.\nlocal function ball_hand(switches_hands)\n    local steer = input.axis(\"LeftX\")\n    if tuning.get(\"use-left-stick\") == 1 and math.abs(steer) >= 30 then\n        local side = steer > 0 and 1 or -1\n        return switches_hands and -side or side\n    end\n    return tuning.get(\"ball-hand\")\nend\n\nlocal hand = ball_hand(true)\n-- Each point stays out for at least 20 ms, so a 60 fps game sees every one.\nlocal step = math.max(20, tuning.get(\"flick-ms\") / 3)\nlocal path = { { 100, 0 }, { 70, -70 }, { 0, -100 } }\nfor i = 1, #path do\n    output.axis(\"RightX\", path[i][1] * hand)\n    output.axis(\"RightY\", path[i][2])\n    wait(step)\nend\noutput.clear()\n"
  },
  {
    "file": "escape",
    "id": "0bc2a0ad-d187-434c-a955-e6991449ddd2",
    "label": "Escape",
    "hint": "Sprints into the move you choose below",
    "source": "-- Escape: hold the right trigger, then play the chosen move.\n-- 1 means the ball is in the right hand, -1 the left. Pushing the left stick picks the side to go to.\nlocal function ball_hand(switches_hands)\n    local steer = input.axis(\"LeftX\")\n    if tuning.get(\"use-left-stick\") == 1 and math.abs(steer) >= 30 then\n        local side = steer > 0 and 1 or -1\n        return switches_hands and -side or side\n    end\n    return tuning.get(\"ball-hand\")\nend\n\n-- Direction for a ball in the right hand, and whether the ball changes hands.\nlocal moves = {\n    { -70, 70, true },   -- Crossover\n    { 100, 0, false },   -- Hesitation\n    { -70, -70, true },  -- Behind the back\n}\nlocal move = moves[tuning.get(\"escape-move\")]\nlocal hand = ball_hand(move[3])\noutput.axis(\"RightTrigger\", 100)\noutput.axis(\"RightX\", 0)\noutput.axis(\"RightY\", 0)\nwait(40)\noutput.axis(\"RightX\", move[1] * hand)\noutput.axis(\"RightY\", move[2])\nwait(tuning.get(\"flick-ms\"))\noutput.clear()\n"
  },
  {
    "file": "breakdown",
    "id": "b1a2b028-ebf5-8da1-f985-d6b3fdd1cc5b",
    "label": "Breakdown",
    "hint": "Sprints, then in and out",
    "source": "-- Breakdown: hold the right trigger, push up and release quickly.\noutput.axis(\"RightTrigger\", 100)\noutput.axis(\"RightX\", 0)\nwait(40)\noutput.axis(\"RightY\", 100)\nwait(tuning.get(\"flick-ms\"))\noutput.clear()\n"
  },
  {
    "file": "size-up",
    "id": "a108b86f-d551-87dc-a5fb-4fba071d9097",
    "label": "Size up",
    "hint": "Repeats while you hold the button",
    "source": "-- Size-up: flick left and right in rhythm while the button is held.\nlocal trigger = input.trigger()\n\n-- Waits, but stops as soon as the button is released.\nlocal function hold(milliseconds)\n    local finish = elapsed() + milliseconds\n    while elapsed() < finish and input.down(trigger) do wait(0) end\nend\n\nlocal side = -tuning.get(\"ball-hand\")\noutput.axis(\"RightY\", 0)\n-- Studio stops any script after 60 seconds. End cleanly before that.\nwhile input.down(trigger) and elapsed() < 55000 do\n    output.axis(\"RightX\", 100 * side)\n    hold(tuning.get(\"flick-ms\"))\n    output.axis(\"RightX\", 0)\n    hold(tuning.get(\"gap-ms\"))\n    side = -side\nend\noutput.clear()\n"
  },
  {
    "file": "combo",
    "id": "4586b16c-2f57-57ae-38a0-c40279ec12d5",
    "label": "Combo",
    "hint": "Plays up to four moves you choose below",
    "source": "-- Combo: play up to four moves in order, following the ball from hand to hand.\n-- 1 means the ball is in the right hand, -1 the left. Pushing the left stick picks the side to go to.\nlocal function ball_hand(switches_hands)\n    local steer = input.axis(\"LeftX\")\n    if tuning.get(\"use-left-stick\") == 1 and math.abs(steer) >= 30 then\n        local side = steer > 0 and 1 or -1\n        return switches_hands and -side or side\n    end\n    return tuning.get(\"ball-hand\")\nend\n\n-- Direction for a ball in the right hand, and whether the ball changes hands.\nlocal moves = {\n    { -70, 70, true },   -- Crossover\n    { -100, 0, true },   -- Between the legs\n    { -70, -70, true },  -- Behind the back\n    { 100, 0, false },   -- Hesitation\n    { 0, 100, false },   -- In and out\n    { 0, -100, false },  -- Stepback\n}\nlocal hand\nfor i = 1, 4 do\n    local move = moves[tuning.get(\"combo-\" .. i)]\n    if move then\n        if hand then\n            output.axis(\"RightX\", 0)\n            output.axis(\"RightY\", 0)\n            wait(tuning.get(\"gap-ms\"))\n        else\n            hand = ball_hand(move[3])\n        end\n        output.axis(\"RightX\", move[1] * hand)\n        output.axis(\"RightY\", move[2])\n        wait(tuning.get(\"flick-ms\"))\n        if move[3] then hand = -hand end\n    end\nend\noutput.clear()\n"
  }
];
export const settings = [
  {
    "id": "flick-ms",
    "label": "Flick length (ms)",
    "default": 60,
    "minimum": 20,
    "maximum": 200,
    "step": 5
  },
  {
    "id": "gap-ms",
    "label": "Gap between moves (ms)",
    "default": 120,
    "minimum": 20,
    "maximum": 500,
    "step": 5
  },
  {
    "id": "ball-hand",
    "label": "Starting ball hand",
    "default": 1,
    "choices": [
      {
        "label": "Right",
        "value": 1
      },
      {
        "label": "Left",
        "value": -1
      }
    ]
  },
  {
    "id": "use-left-stick",
    "label": "Left stick picks the side",
    "default": 1,
    "choices": [
      {
        "label": "On",
        "value": 1
      },
      {
        "label": "Off",
        "value": 0
      }
    ]
  },
  {
    "id": "escape-move",
    "label": "Escape move",
    "default": 1,
    "choices": [
      {
        "label": "Crossover",
        "value": 1
      },
      {
        "label": "Hesitation",
        "value": 2
      },
      {
        "label": "Behind the back",
        "value": 3
      }
    ]
  },
  {
    "id": "combo-1",
    "label": "Combo move 1",
    "default": 1,
    "choices": [
      {
        "label": "None",
        "value": 0
      },
      {
        "label": "Crossover",
        "value": 1
      },
      {
        "label": "Between the legs",
        "value": 2
      },
      {
        "label": "Behind the back",
        "value": 3
      },
      {
        "label": "Hesitation",
        "value": 4
      },
      {
        "label": "In and out",
        "value": 5
      },
      {
        "label": "Stepback",
        "value": 6
      }
    ]
  },
  {
    "id": "combo-2",
    "label": "Combo move 2",
    "default": 3,
    "choices": [
      {
        "label": "None",
        "value": 0
      },
      {
        "label": "Crossover",
        "value": 1
      },
      {
        "label": "Between the legs",
        "value": 2
      },
      {
        "label": "Behind the back",
        "value": 3
      },
      {
        "label": "Hesitation",
        "value": 4
      },
      {
        "label": "In and out",
        "value": 5
      },
      {
        "label": "Stepback",
        "value": 6
      }
    ]
  },
  {
    "id": "combo-3",
    "label": "Combo move 3",
    "default": 0,
    "choices": [
      {
        "label": "None",
        "value": 0
      },
      {
        "label": "Crossover",
        "value": 1
      },
      {
        "label": "Between the legs",
        "value": 2
      },
      {
        "label": "Behind the back",
        "value": 3
      },
      {
        "label": "Hesitation",
        "value": 4
      },
      {
        "label": "In and out",
        "value": 5
      },
      {
        "label": "Stepback",
        "value": 6
      }
    ]
  },
  {
    "id": "combo-4",
    "label": "Combo move 4",
    "default": 0,
    "choices": [
      {
        "label": "None",
        "value": 0
      },
      {
        "label": "Crossover",
        "value": 1
      },
      {
        "label": "Between the legs",
        "value": 2
      },
      {
        "label": "Behind the back",
        "value": 3
      },
      {
        "label": "Hesitation",
        "value": 4
      },
      {
        "label": "In and out",
        "value": 5
      },
      {
        "label": "Stepback",
        "value": 6
      }
    ]
  }
];
