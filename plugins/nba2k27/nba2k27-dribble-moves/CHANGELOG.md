# Changelog

## 2.1.2-experimental.3 - 2027-01-01
- Add a pretrained ResNet-18 option to ball detector training.
- Add Backfill-EarlierBalls.py, which finds where each ball was in the pictures before, and let Collect-BallFrames.py suggest labels with an existing detector.
- Remove a ball's earlier positions when a person moves it in Label-Ball.py.

## 2.1.2-experimental.2 - 2027-01-01
- Show how the ball detector compares with the color search again when Compare mode is on.

## 2.1.2-experimental.1 - 2026-12-31
- Add an Experimental Rust companion that reads the ball hand and passes the current observation to controller scripts.

## 2.1.1 - 2026-12-30
- Save the ball detector's training state after each epoch so interrupted Colab jobs can resume with the same dataset, training code and settings.

## 2.1.0 - 2026-12-30
- Merge Quick Stop into Dribble Moves so quick stops and dribble moves share one listing (saved macros keep working through Studio contract 36).
- Add optional shared object-detector ball tracking with automatic color-search fallback.
- Add ball detector data collection, labeling, audit, training, and evaluation tools.

## 2.0.5 - 2026-12-30
- Number the Elite paddles to match Studio (P1/P2 on the right, P3/P4 on the left). Assigned inputs do not move.
