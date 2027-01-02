# Changelog

## 1.0.10 - 2027-01-01
- Add a Datasets tab to view, correct and approve the pictures that add-ons train on. Each add-on supplies its own labels and rules. The held-out test pictures stay out of reach.
- Keep a person's approved labels safe. Model suggestions and agents cannot approve or replace them.
- Save ball labels with the words and rules the ball detector trainer expects.

## 1.0.9 - 2026-12-30
- Restore the Colab job, saved epoch and candidate location when Vision Training reopens.
- Refresh session status through the local training monitor and show when progress is stale.
- Bind upload consent to the audited input, resume checkpoint and optional connected Drive archive.

## 1.0.8 - 2026-12-30
- Remove redundant confirmed-included-units fields from Google Colab settings; session ceiling and reserve units remain enforced.

## 1.0.7 - 2026-12-30
- Use Title Case for Development Workspace tab labels and enforce tab capitalization guardrails.

## 1.0.6 - 2026-12-30
- Support routing voice offload and TTS jobs through the active Studio AI provider.
