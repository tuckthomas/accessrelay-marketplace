# Train the ball detector

The detector finds the ball in any color or pattern, and the rim. Studio runs it once per picture and shares the result with Dribble Moves, Lockdown Defender and Autopilot. No model ships with the add-ons yet. Without one, every add-on uses its color search as before.

Recordings, pictures and labels are private. Keep them outside the repositories.

## Steps

Use a Python with `torch`, `numpy`, `opencv-python`, `onnx` and `onnxruntime`. Collecting also needs `ffmpeg`. Run the scripts from `training/`.

| Step | Command | Result |
| --- | --- | --- |
| 1. Collect | `python Collect-BallFrames.py --video game.mp4 --from 60 --seconds 30 --out D:/ball-data --split train --session-id … --game-id … --mode … --court … --ball-skin …` | Evenly spaced pictures of one excerpt, with a first guess when `--log` is given |
| 2. Label | `python Label-Ball.py --data D:/ball-data` | A page in the browser. One click places the ball. Mouse alone or keyboard alone is enough |
| 3. Audit | `python Audit-BallDataset.py --data D:/ball-data --out D:/ball-data/audit-1` | Finds shared games, copied pictures, invalid boxes, unreviewed labels and a missing unseen ball skin |
| 4. Train | Run a ball detector recipe from the Google Colab add-on. See **Google Colab** below | FP16 and FP32 ONNX files, `manifest.json` and `training-run.json` |
| 5. Score | `python Evaluate-BallDetector.py --candidate … --data D:/ball-data --logs … --out …` | The candidate against the color search on the held-out games |
| 6. Try | Studio: **Settings → Pose estimation → Object detection → Import detector**, then **Shadow compare** | Counts how often both methods agree. The color search stays in charge |

`--logs` and `--log` take the output of the baseline logger in Autopilot's `tests/Windows`:

```text
AccessRelay.PluginVerification.dll --ball-log <studio folder> <pose model folder> <game.mp4> <from> <seconds> <session>.jsonl <width> <height> [manifest.json]
```

With a manifest it also records which hand and which player the add-ons take from the detected ball.

## Label rules

| Case | Label |
| --- | --- |
| The outline of the ball can be seen | **Visible**, one circle around the full ball |
| A hand, body or object covers part of it | **Partly hidden**, one circle around the full ball |
| The ball is in play but cannot be seen | **Not to be seen**. Training skips the ball in that picture |
| No ball in the picture, such as a menu | **No ball**. These pictures teach what is not a ball |
| Several balls in play, as in a practice gym | One circle for each |
| A basketball that a spectator holds | **Ball outside the game**. It counts neither for nor against the model |

Put a game in one split only. Keep at least one ball skin for the test, and a familiar skin in the same mode beside it. Otherwise the court could explain a difference. Do not open the test before the candidate and its threshold are final. The scoring script keeps a list of every candidate that has seen the test.

## Model

The network is BallNet, written for this project and trained from random weights. It needs no download and has no outside license. An Ultralytics YOLO11 checkpoint would bring the AGPL-3.0 license, and an RT-DETR checkpoint the Apache-2.0 license. Record either one in `training-run.json` before using it.

| Part | Choice | Reason |
| --- | --- | --- |
| Input | 640 × 384, one picture | A 16:9 picture fills 640 × 360 in a 640 × 640 input too. The rest would be padding |
| Scaling | Nearest pixel, top left, 114 | The same as Studio's copy |
| Grid | 4 pixels | A 24-pixel ball at 1440p is 6 pixels wide here |
| Output | `yolo`, one box per peak | Fits Studio's detector contract |
| Comparison | `--frames 3` | Adds the pictures 33 and 67 ms earlier |

Training changes the colors on purpose: any hue, gray pictures, brightness and contrast for the whole picture, and new skins, stripes, prints, glow, blur and cover on the ball itself. Compare changes to the training on validation, not on the test.

## Google Colab

Train on Colab, not on the gaming PC. The Google Colab add-on lists four recipes. They use the same pictures and differ in one setting, so validation shows what that setting is worth.

| Recipe | Setting |
| --- | --- |
| **NBA 2K27 ball detector training** | The base for each comparison |
| **… extra drawn balls** | `--extra-balls 3` places up to three more balls in each picture. Some are drawn. Others are cut from the training pictures |
| **… three pictures** | `--frames 3` |
| **… without ball color changes** | `--no-local` leaves the real ball's colors alone |

1. In Studio, choose Google Colab as the active AI provider. Confirm the included allowance and set the unit limit.
2. Choose the `sessions` folder as the dataset, and 60 epochs. The `test` folder stays on this PC. The audit stops an upload that contains a held-out game or picture.
3. Approve the upload. The run uses your Colab compute units and starts only after this step.

No detector has been trained on Colab yet, so there are no results to compare.

## Limits before use

These are set in `ball_metrics.py` before any test is opened.

| Measure on the test split | Limit |
| --- | --- |
| Visible balls found | At least 90% |
| Visible balls found, unseen skin | At least 85% |
| Gain over the color search | At least 5 points, and above 0 in the 95% interval by game |
| False balls per 1,000 pictures without a ball | At most 20 |
| Middle distance from the true center | At most 0.15 ball diameters |
| Test games | At least 3 |

A detection is right when its center is within half the ball's diameter, or within 2 model pixels for a very small ball. Labels that only an AI assistant reviewed never count as final evidence.

