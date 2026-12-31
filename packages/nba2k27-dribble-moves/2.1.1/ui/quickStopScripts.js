export const moves = [
  {
    "file": "auto-quick-stop",
    "id": "7a4e1c01-27aa-4c0b-8b1d-000000000001",
    "label": "Auto Quick Stop",
    "mode": "auto",
    "hint": "Uses Pose Tracking to flick opposite the ball hand. Uses the fallback hand if tracking is unavailable or stale.",
    "source": "-- Snapshot the latest possession estimate once, before moving either stick.\nlocal dir = input.signal(\"nba2k27-dribble-moves\")\nif dir == 0 then dir = tuning.get(\"ball-hand\") end\n\n-- Kill sprint and movement momentum immediately.\noutput.axis(\"RightTrigger\", 0)\noutput.axis(\"LeftX\", 0)\noutput.axis(\"LeftY\", 0)\n\n-- Micro-flick opposite the ball hand to trigger the quick-stop animation.\noutput.axis(\"RightX\", -100 * dir)\noutput.axis(\"RightY\", 0)\nwait(tuning.get(\"flick-ms\"))\n\n-- Center the right stick and keep feet planted for the settle pause.\noutput.axis(\"RightX\", 0)\nlocal settle = tuning.get(\"settle-ms\")\nif settle > 0 then wait(settle) end\n\noutput.clear()\n"
  },
  {
    "file": "auto-quick-stop-right",
    "id": "7a4e1c03-27aa-4c0b-8b1d-000000000003",
    "label": "Auto Quick Stop (Ball Right Hand)",
    "mode": "auto",
    "hint": "Always flicks the right stick left, regardless of movement or tracking.",
    "source": "local dir = 1\n\n-- Kill sprint and movement momentum immediately.\noutput.axis(\"RightTrigger\", 0)\noutput.axis(\"LeftX\", 0)\noutput.axis(\"LeftY\", 0)\n\n-- Micro-flick opposite the ball hand to trigger the quick-stop animation.\noutput.axis(\"RightX\", -100 * dir)\noutput.axis(\"RightY\", 0)\nwait(tuning.get(\"flick-ms\"))\n\n-- Center the right stick and keep feet planted for the settle pause.\noutput.axis(\"RightX\", 0)\nlocal settle = tuning.get(\"settle-ms\")\nif settle > 0 then wait(settle) end\n\noutput.clear()\n"
  },
  {
    "file": "auto-quick-stop-left",
    "id": "7a4e1c04-27aa-4c0b-8b1d-000000000004",
    "label": "Auto Quick Stop (Ball Left Hand)",
    "mode": "auto",
    "hint": "Always flicks the right stick right, regardless of movement or tracking.",
    "source": "local dir = -1\n\n-- Kill sprint and movement momentum immediately.\noutput.axis(\"RightTrigger\", 0)\noutput.axis(\"LeftX\", 0)\noutput.axis(\"LeftY\", 0)\n\n-- Micro-flick opposite the ball hand to trigger the quick-stop animation.\noutput.axis(\"RightX\", -100 * dir)\noutput.axis(\"RightY\", 0)\nwait(tuning.get(\"flick-ms\"))\n\n-- Center the right stick and keep feet planted for the settle pause.\noutput.axis(\"RightX\", 0)\nlocal settle = tuning.get(\"settle-ms\")\nif settle > 0 then wait(settle) end\n\noutput.clear()\n"
  },
  {
    "file": "l2-quick-stop",
    "id": "7a4e1c02-27aa-4c0b-8b1d-000000000002",
    "label": "L2 / LT Quick Stop",
    "mode": "l2",
    "hint": "Kills sprint and movement, pulses L2 / LT to brake cleanly, and plants your feet.",
    "source": "-- L2 / LT Quick Stop: kill sprint & movement, tap L2 / LT to brake cleanly, settle feet.\noutput.axis(\"RightTrigger\", 0)\noutput.axis(\"LeftX\", 0)\noutput.axis(\"LeftY\", 0)\n\n-- Pulse L2 / LT to cancel dribble momentum and plant feet.\noutput.axis(\"LeftTrigger\", 100)\nwait(tuning.get(\"l2-tap-ms\"))\noutput.axis(\"LeftTrigger\", 0)\n\n-- Keep feet neutral while the shooter finishes setting up.\nlocal settle = tuning.get(\"settle-ms\")\nif settle > 0 then wait(settle) end\n\noutput.clear()\n"
  }
];
export const settings = [
  {
    "id": "flick-ms",
    "label": "Auto flick length (ms)",
    "default": 40,
    "minimum": 20,
    "maximum": 120,
    "step": 5
  },
  {
    "id": "l2-tap-ms",
    "label": "L2 / LT tap length (ms)",
    "default": 45,
    "minimum": 20,
    "maximum": 120,
    "step": 5
  },
  {
    "id": "settle-ms",
    "label": "Feet settle pause (ms)",
    "default": 45,
    "minimum": 0,
    "maximum": 150,
    "step": 5
  },
  {
    "id": "ball-hand",
    "label": "Fallback ball hand",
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
  }
];
