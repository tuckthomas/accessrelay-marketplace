#!/usr/bin/env python3
"""Stage 0 data contract, validators, legal-action masking, and synthetic generator.

Offline only: no Python process runs in Studio's production capture/control loop.
Schema version 1 aligns with plugins/nba2k27-autopilot/docs/Autopilot-ML.md.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import math
from pathlib import Path
import random
import sys
from typing import Any

SCHEMA_VERSION = 1
CONTRACT_ID = "nba2k27-autopilot-ml-v1"
COORDINATE_FRAME = "court_feet_hoop_origin_v1"

# Coordinate frame notes:
#   Origin (0.0, 0.0): hoop center projected onto the floor (offensive half-court).
#   +x (feet): lateral toward the right sideline, valid range [-25.0, +25.0].
#   +y (feet): distance downcourt away from the baseline/hoop toward midcourt, [0.0, +41.75] frontcourt.
#   Hoop center sits 5.25 ft inside the baseline; backcourt starts beyond y = 41.75 ft.
COURT_HALF_WIDTH_FT = 25.0
HOOP_FROM_BASELINE_FT = 5.25
ARC_RADIUS_FT = 23.75
CORNER_THREE_X_FT = 22.0
CORNER_THREE_MAX_Y_FT = 9.0
KEY_HALF_WIDTH_FT = 8.0
KEY_MAX_Y_FT = 13.75
BACKCOURT_Y_FT = 41.75

SPLITS = ("train", "validation", "test")
GOALS = ("mid_range_only", "three_point_only", "sequential")
PHASES = ("inbound", "offense_live", "shot_release", "rebound", "defense_live", "stoppage")
HAND_VALUES = ("unknown", "left", "right")
ZONES = ("mid_range", "three_point", "paint", "backcourt", "out_of_bounds", "unknown")

ACTION_VOCABULARY = (
    "wait",
    "bring_up",
    "move_target",
    "change_pace",
    "dribble_hesitation",
    "dribble_in_and_out",
    "dribble_crossover",
    "dribble_behind_back",
    "dribble_between_legs",
    "dribble_escape",
    "dribble_size_up",
    "dribble_stepback",
    "counter",
    "quick_stop",
    "shoot",
    "inbound",
    "pass",
    "defend",
    "contest",
    "rebound",
    "steal",
)
ACTION_TO_INDEX = {name: idx for idx, name in enumerate(ACTION_VOCABULARY)}

HAND_DEPENDENT_ACTIONS = frozenset((
    "dribble_hesitation",
    "dribble_in_and_out",
    "dribble_crossover",
    "dribble_behind_back",
    "dribble_between_legs",
    "dribble_escape",
    "dribble_size_up",
    "dribble_stepback",
    "counter",
))

OFFENSIVE_LIVE_ONLY_ACTIONS = frozenset((
    "bring_up",
    "move_target",
    "change_pace",
    "dribble_hesitation",
    "dribble_in_and_out",
    "dribble_crossover",
    "dribble_behind_back",
    "dribble_between_legs",
    "dribble_escape",
    "dribble_size_up",
    "dribble_stepback",
    "counter",
    "quick_stop",
    "shoot",
    "pass",
))

DEFENSIVE_ACTIONS = frozenset(("defend", "contest", "steal"))

FEATURE_SPECS = (
    ("player_x_ft", "ft", "Controlled player x position relative to hoop center (0 when missing)"),
    ("player_y_ft", "ft", "Controlled player y distance from hoop toward midcourt (0 when missing)"),
    ("player_vx_fps", "ft/s", "Controlled player lateral velocity"),
    ("player_vy_fps", "ft/s", "Controlled player downcourt velocity"),
    ("player_pos_missing", "flag", "1 when player floor position is missing or invalid, else 0"),
    ("player_pos_conf", "ratio", "Floor projection confidence in [0, 1]"),
    ("distance_to_hoop_ft", "ft", "Euclidean distance from player to hoop center (0 when missing)"),
    ("distance_to_arc_ft", "ft", "Signed distance to 3pt arc: positive inside, negative beyond"),
    ("distance_to_key_ft", "ft", "Signed distance to paint boundary: negative inside key"),
    ("ball_hand_left", "flag", "1 when observed ball hand is left"),
    ("ball_hand_right", "flag", "1 when observed ball hand is right"),
    ("ball_hand_unknown", "flag", "1 when ball hand is unknown or stale"),
    ("defender_x_ft", "ft", "Primary defender x position (0 when missing)"),
    ("defender_y_ft", "ft", "Primary defender y position (0 when missing)"),
    ("defender_vx_fps", "ft/s", "Primary defender lateral velocity"),
    ("defender_vy_fps", "ft/s", "Primary defender downcourt velocity"),
    ("defender_distance_ft", "ft", "Distance between player and defender (0 when missing)"),
    ("defender_closing_fps", "ft/s", "Defender closing speed toward player (positive closing)"),
    ("defender_missing", "flag", "1 when no sustained defender track is present"),
    ("defender_conf", "ratio", "Defender track confidence in [0, 1]"),
    ("shot_clock_s", "s", "Remaining shot clock seconds"),
    ("game_clock_s", "s", "Remaining game clock seconds"),
    ("obs_age_ms", "ms", "Observation age at availability timestamp in milliseconds"),
    ("goal_mid_range", "flag", "1 when active goal is mid_range_only"),
    ("goal_three_point", "flag", "1 when active goal is three_point_only"),
    ("goal_sequential", "flag", "1 when active goal is sequential"),
    ("phase_offense", "flag", "1 when phase is offense_live"),
    ("phase_defense", "flag", "1 when phase is defense_live"),
    ("phase_rebound", "flag", "1 when phase is rebound"),
    ("phase_inbound", "flag", "1 when phase is inbound"),
    ("is_in_mid_range_zone", "flag", "1 when player floor position classifies as mid_range"),
    ("is_in_three_zone", "flag", "1 when player floor position classifies as three_point"),
    ("is_in_paint_zone", "flag", "1 when player floor position classifies as paint"),
    ("player_balance", "ratio", "Estimated balance/settle quality in [0, 1]"),
    ("dribble_moves_available", "flag", "1 when Dribble Moves plugin is available and enabled"),
    ("allow_stepbacks", "flag", "1 when Allow stepbacks switch is enabled"),
    ("allow_hesitations", "flag", "1 when Allow hesitations switch is enabled"),
    ("allow_counters", "flag", "1 when Allow counters switch is enabled"),
    ("allow_pass", "flag", "1 when passing is permitted"),
    ("allow_steal", "flag", "1 when Attempt steals switch is enabled"),
)
FEATURE_NAMES = tuple(name for name, _, _ in FEATURE_SPECS)
FEATURE_INDEX = {name: idx for idx, name in enumerate(FEATURE_NAMES)}


def is_finite_number(value: Any) -> bool:
    return not isinstance(value, bool) and isinstance(value, (int, float)) and math.isfinite(value)


def sha256_bytes(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(65536), b""):
            digest.update(chunk)
    return digest.hexdigest()


def child_path(base_dir: Path, relative: str) -> Path:
    if not isinstance(relative, str) or not relative or Path(relative).is_absolute():
        raise ValueError(f"Expected a non-empty relative path, got: {relative!r}")
    resolved_base = base_dir.resolve()
    candidate = (resolved_base / relative).resolve()
    if not candidate.is_relative_to(resolved_base):
        raise ValueError(f"Path escapes dataset directory: {relative!r}")
    return candidate


def compute_dataset_sha256(splits_meta: dict[str, dict[str, Any]], sequence_length: int) -> str:
    payload = {
        "schemaVersion": SCHEMA_VERSION,
        "contractId": CONTRACT_ID,
        "coordinateFrame": COORDINATE_FRAME,
        "featureNames": list(FEATURE_NAMES),
        "actionVocabulary": list(ACTION_VOCABULARY),
        "sequenceLength": sequence_length,
        "splits": {
            split: {
                "file": splits_meta[split]["file"],
                "sha256": splits_meta[split]["sha256"],
                "recordCount": splits_meta[split]["recordCount"],
            }
            for split in sorted(splits_meta.keys())
        },
    }
    encoded = json.dumps(payload, sort_keys=True, separators=(",", ":")).encode("utf-8")
    return sha256_bytes(encoded)


def signed_distance_to_arc_ft(x_ft: float, y_ft: float) -> float:
    if y_ft <= CORNER_THREE_MAX_Y_FT:
        return CORNER_THREE_X_FT - abs(x_ft)
    return ARC_RADIUS_FT - math.hypot(x_ft, y_ft)


def signed_distance_to_key_ft(x_ft: float, y_ft: float) -> float:
    dx = abs(x_ft) - KEY_HALF_WIDTH_FT
    dy = y_ft - KEY_MAX_Y_FT
    if dx <= 0.0 and dy <= 0.0:
        return max(dx, dy)  # negative inside the key
    return math.hypot(max(dx, 0.0), max(dy, 0.0))


def classify_zone(x_ft: float | None, y_ft: float | None) -> str:
    if x_ft is None or y_ft is None or not is_finite_number(x_ft) or not is_finite_number(y_ft):
        return "unknown"
    if abs(x_ft) > COURT_HALF_WIDTH_FT or y_ft < -HOOP_FROM_BASELINE_FT:
        return "out_of_bounds"
    if y_ft > BACKCOURT_Y_FT:
        return "backcourt"
    if abs(x_ft) <= KEY_HALF_WIDTH_FT and y_ft <= KEY_MAX_Y_FT:
        return "paint"
    if signed_distance_to_arc_ft(x_ft, y_ft) < 0.0:
        return "three_point"
    return "mid_range"


def is_out_of_zone_shot(goal: str, zone: str) -> bool:
    if goal == "mid_range_only":
        return zone != "mid_range"
    if goal == "three_point_only":
        return zone != "three_point"
    if goal == "sequential":
        return zone not in ("mid_range", "three_point")
    raise ValueError(f"Unknown goal: {goal!r}")


def build_eligible_mask(
    goal: str,
    phase: str,
    ball_hand: str,
    player_zone: str,
    stepback_landing_zone: str | None = None,
    dribble_moves_available: bool = True,
    allow_stepbacks: bool = True,
    allow_hesitations: bool = True,
    allow_counters: bool = True,
    allow_pass: bool = False,
    allow_steal: bool = False,
) -> tuple[list[bool], dict[str, str]]:
    mask = [False] * len(ACTION_VOCABULARY)
    reasons: dict[str, str] = {}

    def allow(action: str) -> None:
        mask[ACTION_TO_INDEX[action]] = True

    def deny(action: str, reason: str) -> None:
        mask[ACTION_TO_INDEX[action]] = False
        reasons[action] = reason

    # wait is always safe/legal as a neutral fallback.
    allow("wait")

    if phase == "stoppage":
        for name in ACTION_VOCABULARY:
            if name != "wait":
                deny(name, "stoppage_phase")
        return mask, reasons

    if phase == "inbound":
        allow("inbound")
        for name in ACTION_VOCABULARY:
            if name not in ("wait", "inbound"):
                deny(name, "inbound_phase")
        return mask, reasons

    if phase == "rebound":
        allow("rebound")
        allow("move_target")
        for name in ACTION_VOCABULARY:
            if name not in ("wait", "rebound", "move_target"):
                deny(name, "rebound_phase_no_putback")
        return mask, reasons

    if phase == "defense_live":
        allow("defend")
        allow("contest")
        allow("rebound")
        allow("move_target")
        if allow_steal:
            allow("steal")
        else:
            deny("steal", "steal_disabled")
        for name in OFFENSIVE_LIVE_ONLY_ACTIONS:
            deny(name, "defense_phase_no_offense")
        deny("inbound", "not_inbound_phase")
        return mask, reasons

    # offense_live or shot_release
    for name in DEFENSIVE_ACTIONS:
        deny(name, "offense_phase_no_defense")
    deny("inbound", "not_inbound_phase")
    deny("rebound", "offense_live_not_rebound")

    allow("bring_up")
    allow("move_target")
    allow("change_pace")
    allow("quick_stop")

    if allow_pass:
        allow("pass")
    else:
        deny("pass", "pass_disabled")

    if not dribble_moves_available:
        for name in HAND_DEPENDENT_ACTIONS:
            deny(name, "dribble_moves_unavailable")
    elif ball_hand == "unknown":
        for name in HAND_DEPENDENT_ACTIONS:
            deny(name, "unknown_ball_hand")
    else:
        for name in HAND_DEPENDENT_ACTIONS:
            allow(name)
        if not allow_hesitations:
            deny("dribble_hesitation", "hesitations_disabled")
        if not allow_counters:
            deny("counter", "counters_disabled")
        if not allow_stepbacks:
            deny("dribble_stepback", "stepbacks_disabled")
        elif goal == "mid_range_only" and stepback_landing_zone is not None and stepback_landing_zone != "mid_range":
            deny("dribble_stepback", f"stepback_lands_{stepback_landing_zone}_in_mid_range_only")

    if is_out_of_zone_shot(goal, player_zone):
        deny("shoot", f"out_of_zone_{player_zone}_for_{goal}")
    elif phase == "shot_release" or player_zone in ("mid_range", "three_point"):
        allow("shoot")
    else:
        deny("shoot", "zone_not_shootable")

    return mask, reasons


def validate_manifest_structure(manifest: Any) -> list[str]:
    errors: list[str] = []
    if not isinstance(manifest, dict):
        return ["dataset-manifest.json must be a JSON object"]
    if manifest.get("schemaVersion") != SCHEMA_VERSION:
        errors.append(f"Expected schemaVersion={SCHEMA_VERSION}, got {manifest.get('schemaVersion')!r}")
    if manifest.get("coordinateFrame") != COORDINATE_FRAME:
        errors.append(f"Expected coordinateFrame={COORDINATE_FRAME!r}, got {manifest.get('coordinateFrame')!r}")
    if tuple(manifest.get("featureNames", ())) != FEATURE_NAMES:
        errors.append("manifest.featureNames does not match Stage 0 FEATURE_NAMES order")
    if tuple(manifest.get("actionVocabulary", ())) != ACTION_VOCABULARY:
        errors.append("manifest.actionVocabulary does not match Stage 0 ACTION_VOCABULARY order")
    seq_len = manifest.get("sequenceLength")
    if isinstance(seq_len, bool) or not isinstance(seq_len, int) or seq_len < 1 or seq_len > 64:
        errors.append(f"Invalid sequenceLength: {seq_len!r}")
    splits = manifest.get("splits")
    if not isinstance(splits, dict) or not splits:
        errors.append("manifest.splits must be a non-empty object")
    else:
        for split in SPLITS:
            if split not in splits:
                errors.append(f"Missing required split in manifest: {split}")
                continue
            entry = splits[split]
            if not isinstance(entry, dict):
                errors.append(f"Split entry {split} must be an object")
                continue
            for key in ("file", "sha256", "recordCount"):
                if key not in entry:
                    errors.append(f"Split entry {split} missing required field {key!r}")
    if not isinstance(manifest.get("datasetSha256"), str) or len(manifest.get("datasetSha256", "")) != 64:
        errors.append("manifest.datasetSha256 must be a 64-char hex SHA-256 string")
    return errors


def validate_record(record: Any, expected_split: str, expected_seq_len: int) -> tuple[list[str], list[str]]:
    errors: list[str] = []
    warnings: list[str] = []
    if not isinstance(record, dict):
        return ["Record must be a JSON object"], warnings
    if record.get("schemaVersion") != SCHEMA_VERSION:
        errors.append(f"schemaVersion={record.get('schemaVersion')!r} != {SCHEMA_VERSION}")
    for key in ("recordId", "gameId", "sessionId", "possessionId"):
        if not isinstance(record.get(key), str) or not record.get(key):
            errors.append(f"Missing/empty string field {key!r}")
    if record.get("split") != expected_split:
        errors.append(f"Record split {record.get('split')!r} != manifest split {expected_split!r}")

    goal = record.get("goal")
    if goal not in GOALS:
        errors.append(f"Invalid goal: {goal!r}")
    phase = record.get("phase")
    if phase not in PHASES:
        errors.append(f"Invalid phase: {phase!r}")
    ball_hand = record.get("ballHand")
    if ball_hand not in HAND_VALUES:
        errors.append(f"Invalid ballHand: {ball_hand!r}")
    defender_present = record.get("defenderPresent")
    if not isinstance(defender_present, bool):
        errors.append("defenderPresent must be a boolean")

    decision_ticks = record.get("decisionTimestampTicks")
    freq = record.get("stopwatchFrequency")
    if not is_finite_number(decision_ticks) or not isinstance(decision_ticks, int) or decision_ticks < 0:
        errors.append("decisionTimestampTicks must be a non-negative integer")
    if not is_finite_number(freq) or freq <= 0:
        errors.append("stopwatchFrequency must be positive")

    window = record.get("observationWindow")
    if not isinstance(window, list) or len(window) != expected_seq_len:
        errors.append(f"observationWindow must be a list of length {expected_seq_len}")
    else:
        prev_capture = -1
        for idx, frame in enumerate(window):
            if not isinstance(frame, dict):
                errors.append(f"observationWindow[{idx}] must be an object")
                continue
            cap = frame.get("captureTicks")
            avail = frame.get("availableTicks")
            if isinstance(cap, bool) or not isinstance(cap, int) or cap < 0:
                errors.append(f"observationWindow[{idx}].captureTicks invalid")
            elif cap < prev_capture:
                errors.append(f"observationWindow[{idx}].captureTicks decreases ({cap} < {prev_capture})")
            else:
                prev_capture = cap
            if isinstance(avail, bool) or not isinstance(avail, int) or avail < 0:
                errors.append(f"observationWindow[{idx}].availableTicks invalid")
            elif isinstance(cap, int) and avail < cap:
                errors.append(f"observationWindow[{idx}] availableTicks < captureTicks ({avail} < {cap})")
            if isinstance(decision_ticks, int):
                if isinstance(cap, int) and cap > decision_ticks:
                    errors.append(f"Future frame leakage: captureTicks {cap} > decisionTimestampTicks {decision_ticks}")
                if isinstance(avail, int) and avail > decision_ticks:
                    errors.append(f"Future frame leakage: availableTicks {avail} > decisionTimestampTicks {decision_ticks}")

            feats = frame.get("features")
            if not isinstance(feats, list) or len(feats) != len(FEATURE_NAMES):
                errors.append(f"observationWindow[{idx}].features must have length {len(FEATURE_NAMES)}")
            elif not all(is_finite_number(v) for v in feats):
                errors.append(f"observationWindow[{idx}].features contains non-finite value")
            elif idx == len(window) - 1:
                if ball_hand == "unknown" and feats[FEATURE_INDEX["ball_hand_unknown"]] < 0.5:
                    errors.append("ballHand=='unknown' requires ball_hand_unknown feature == 1")
                if defender_present is False and feats[FEATURE_INDEX["defender_missing"]] < 0.5:
                    errors.append("defenderPresent==False requires defender_missing feature == 1")

    geometry = record.get("geometry")
    if not isinstance(geometry, dict):
        errors.append("geometry must be an object")
        player_zone = "unknown"
        landing_zone = "unknown"
    else:
        player_zone = geometry.get("playerZone")
        landing_zone = geometry.get("landingZone", player_zone)
        if player_zone not in ZONES:
            errors.append(f"Invalid geometry.playerZone: {player_zone!r}")
        if landing_zone not in ZONES:
            errors.append(f"Invalid geometry.landingZone: {landing_zone!r}")
        px, py = geometry.get("playerXFt"), geometry.get("playerYFt")
        if px is not None and py is not None:
            computed = classify_zone(px, py)
            if player_zone in ZONES and player_zone != computed:
                errors.append(f"geometry.playerZone {player_zone!r} disagrees with coordinates ({px}, {py}) -> {computed!r}")

    mask = record.get("eligibleMask")
    chosen = record.get("chosenAction")
    chosen_idx = record.get("chosenActionIndex")
    if not isinstance(mask, list) or len(mask) != len(ACTION_VOCABULARY) or not all(isinstance(v, bool) for v in mask):
        errors.append(f"eligibleMask must be a list of {len(ACTION_VOCABULARY)} booleans")
    else:
        if not any(mask):
            errors.append("eligibleMask must contain at least one eligible action")
        if chosen not in ACTION_TO_INDEX:
            errors.append(f"Invalid chosenAction: {chosen!r}")
        else:
            expected_idx = ACTION_TO_INDEX[chosen]
            if chosen_idx != expected_idx:
                errors.append(f"chosenActionIndex {chosen_idx!r} != {expected_idx} for {chosen!r}")
            if not mask[expected_idx]:
                errors.append(f"Illegal chosenAction {chosen!r}: eligibleMask[{expected_idx}] is False")
        if goal in GOALS and player_zone in ZONES:
            shoot_idx = ACTION_TO_INDEX["shoot"]
            if mask[shoot_idx] and (is_out_of_zone_shot(goal, player_zone) or is_out_of_zone_shot(goal, landing_zone)):
                errors.append(
                    f"Out-of-zone shoot enabled in eligibleMask for goal={goal}, playerZone={player_zone}, landingZone={landing_zone}"
                )
            if goal == "mid_range_only" and phase == "offense_live":
                stepback_idx = ACTION_TO_INDEX["dribble_stepback"]
                sb_zone = geometry.get("stepbackLandingZone") if isinstance(geometry, dict) else None
                if mask[stepback_idx] and sb_zone is not None and sb_zone != "mid_range":
                    errors.append(f"Illegal dribble_stepback enabled in mid_range_only landing in {sb_zone}")
        if ball_hand == "unknown":
            for name in HAND_DEPENDENT_ACTIONS:
                if mask[ACTION_TO_INDEX[name]]:
                    errors.append(f"Hand-dependent action {name!r} enabled when ballHand=='unknown'")
        if phase == "defense_live":
            for name in OFFENSIVE_LIVE_ONLY_ACTIONS:
                if mask[ACTION_TO_INDEX[name]]:
                    errors.append(f"Offensive action {name!r} enabled during defense_live")
        elif phase in ("offense_live", "shot_release"):
            for name in DEFENSIVE_ACTIONS:
                if mask[ACTION_TO_INDEX[name]]:
                    errors.append(f"Defensive action {name!r} enabled during {phase}")
        if isinstance(geometry, dict) and geometry.get("playerZone") == "unknown" and phase == "offense_live":
            warnings.append("Missing floor zone during offense_live")

    return errors, warnings


def validate_split_isolation(game_ids_by_split: dict[str, set[str]], session_ids_by_split: dict[str, set[str]]) -> list[str]:
    errors: list[str] = []
    split_names = sorted(game_ids_by_split.keys())
    for i, left in enumerate(split_names):
        for right in split_names[i + 1:]:
            game_overlap = sorted(game_ids_by_split[left] & game_ids_by_split[right])
            if game_overlap:
                errors.append(f"Game ID overlap between {left} and {right}: {game_overlap}")
            session_overlap = sorted(session_ids_by_split[left] & session_ids_by_split[right])
            if session_overlap:
                errors.append(f"Session ID overlap between {left} and {right}: {session_overlap}")
    return errors


def _make_feature_vector(
    player_x: float | None,
    player_y: float | None,
    player_vx: float,
    player_vy: float,
    player_conf: float,
    ball_hand: str,
    def_x: float | None,
    def_y: float | None,
    def_vx: float,
    def_vy: float,
    def_conf: float,
    shot_clock_s: float,
    game_clock_s: float,
    obs_age_ms: float,
    goal: str,
    phase: str,
    balance: float,
    dribble_ok: bool,
    allow_stepbacks: bool,
    allow_hesitations: bool,
    allow_counters: bool,
    allow_pass: bool,
    allow_steal: bool,
) -> list[float]:
    p_missing = player_x is None or player_y is None
    px = 0.0 if p_missing else float(player_x)
    py = 0.0 if p_missing else float(player_y)
    dist_hoop = 0.0 if p_missing else math.hypot(px, py)
    dist_arc = 0.0 if p_missing else signed_distance_to_arc_ft(px, py)
    dist_key = 0.0 if p_missing else signed_distance_to_key_ft(px, py)
    zone = classify_zone(player_x, player_y)

    d_missing = def_x is None or def_y is None
    dx = 0.0 if d_missing else float(def_x)
    dy = 0.0 if d_missing else float(def_y)
    if p_missing or d_missing:
        def_dist = 0.0
        closing = 0.0
    else:
        rx, ry = px - dx, py - dy
        def_dist = math.hypot(rx, ry)
        closing = 0.0 if def_dist < 1e-6 else (def_vx * rx + def_vy * ry) / def_dist

    return [
        round(px, 4),
        round(py, 4),
        round(player_vx, 4),
        round(player_vy, 4),
        1.0 if p_missing else 0.0,
        round(0.0 if p_missing else player_conf, 4),
        round(dist_hoop, 4),
        round(dist_arc, 4),
        round(dist_key, 4),
        1.0 if ball_hand == "left" else 0.0,
        1.0 if ball_hand == "right" else 0.0,
        1.0 if ball_hand == "unknown" else 0.0,
        round(dx, 4),
        round(dy, 4),
        round(def_vx, 4),
        round(def_vy, 4),
        round(def_dist, 4),
        round(closing, 4),
        1.0 if d_missing else 0.0,
        round(0.0 if d_missing else def_conf, 4),
        round(shot_clock_s, 3),
        round(game_clock_s, 3),
        round(obs_age_ms, 2),
        1.0 if goal == "mid_range_only" else 0.0,
        1.0 if goal == "three_point_only" else 0.0,
        1.0 if goal == "sequential" else 0.0,
        1.0 if phase in ("offense_live", "shot_release") else 0.0,
        1.0 if phase == "defense_live" else 0.0,
        1.0 if phase == "rebound" else 0.0,
        1.0 if phase == "inbound" else 0.0,
        1.0 if zone == "mid_range" else 0.0,
        1.0 if zone == "three_point" else 0.0,
        1.0 if zone == "paint" else 0.0,
        round(balance, 4),
        1.0 if dribble_ok else 0.0,
        1.0 if allow_stepbacks else 0.0,
        1.0 if allow_hesitations else 0.0,
        1.0 if allow_counters else 0.0,
        1.0 if allow_pass else 0.0,
        1.0 if allow_steal else 0.0,
    ]


def _pick_synthetic_action(
    rng: random.Random,
    goal: str,
    phase: str,
    player_zone: str,
    ball_hand: str,
    def_dist: float | None,
    shot_clock_s: float,
    eligible_mask: list[bool],
) -> str:
    def allowed(name: str) -> bool:
        return eligible_mask[ACTION_TO_INDEX[name]]

    if phase == "inbound":
        return "inbound"
    if phase == "rebound":
        return "rebound" if rng.random() < 0.75 else "move_target"
    if phase == "defense_live":
        if def_dist is not None and def_dist < 4.5 and rng.random() < 0.55:
            return "contest"
        if allowed("steal") and def_dist is not None and def_dist < 3.5 and rng.random() < 0.25:
            return "steal"
        return "defend"

    if player_zone == "backcourt":
        return "bring_up"
    if player_zone == "unknown":
        return "wait" if rng.random() < 0.6 else "move_target"

    # Open legal jumper
    is_open = def_dist is None or def_dist >= 5.5
    if allowed("shoot") and (is_open or shot_clock_s < 4.0):
        return "shoot"
    if ball_hand == "unknown":
        return "move_target" if rng.random() < 0.7 else "quick_stop"

    if goal == "mid_range_only" and player_zone == "mid_range":
        if allowed("dribble_escape") and def_dist is not None and def_dist < 4.0:
            return "dribble_escape"
        if allowed("dribble_hesitation") and rng.random() < 0.25:
            return "dribble_hesitation"
        if allowed("dribble_crossover") and rng.random() < 0.25:
            return "dribble_crossover"
        if allowed("dribble_between_legs") and rng.random() < 0.2:
            return "dribble_between_legs"
        if allowed("dribble_behind_back") and rng.random() < 0.15:
            return "dribble_behind_back"
        if allowed("dribble_in_and_out") and rng.random() < 0.15:
            return "dribble_in_and_out"
        if allowed("dribble_size_up") and rng.random() < 0.15:
            return "dribble_size_up"
        if allowed("counter") and rng.random() < 0.15:
            return "counter"
        if allowed("dribble_stepback") and rng.random() < 0.2:
            return "dribble_stepback"
        return "quick_stop" if rng.random() < 0.5 else "change_pace"

    return "move_target" if rng.random() < 0.7 else "change_pace"


def generate_synthetic_dataset(
    out_dir: str | Path,
    seed: int = 42,
    overlap_test: bool = False,
    sequence_length: int = 4,
    games_per_split: tuple[int, int, int] = (3, 1, 1),
    records_per_game: int = 24,
) -> Path:
    """Write a deterministic synthetic Stage 0/3 dataset + dataset-manifest.json."""
    out_path = Path(out_dir)
    out_path.mkdir(parents=True, exist_ok=True)
    rng = random.Random(seed)
    freq = 10_000_000  # 10 MHz synthetic monotonic QPC clock
    step_ticks = 333_333  # ~33.3 ms (30 Hz)
    base_ticks = 1_000_000_000

    splits_meta: dict[str, dict[str, Any]] = {}
    record_counter = 0
    tick_cursor = base_ticks
    shared_overlap_game = "game_train_00"
    shared_overlap_session = "sess_train_00"

    for split_idx, split in enumerate(SPLITS):
        num_games = games_per_split[split_idx]
        filename = f"{split}.jsonl"
        file_path = out_path / filename
        lines: list[str] = []
        game_ids: set[str] = set()
        session_ids: set[str] = set()

        for g in range(num_games):
            game_id = f"game_{split}_{g:02d}"
            session_id = f"sess_{split}_{g:02d}"
            if overlap_test and split == "validation" and g == 0:
                game_id = shared_overlap_game
                session_id = shared_overlap_session
            game_ids.add(game_id)
            session_ids.add(session_id)

            for r in range(records_per_game):
                record_counter += 1
                possession_id = f"{game_id}_pos_{r // 4:02d}"
                goal = "mid_range_only" if (r % 5 != 4) else ("three_point_only" if r % 10 == 4 else "sequential")

                # Guarantee deterministic coverage of edge cases in every game.
                edge_slot = r % 12
                if edge_slot == 0:
                    # Edge case: unknown hand in mid-range.
                    phase = "offense_live"
                    ball_hand = "unknown"
                    px, py = round(rng.uniform(-12.0, 12.0), 2), round(rng.uniform(14.5, 19.5), 2)
                    dx, dy = round(px + rng.uniform(-3.0, 3.0), 2), round(py - 2.8, 2)
                    sb_land_x, sb_land_y = px, py + 4.0
                elif edge_slot == 1:
                    # Edge case: missing defender with open mid-range shot.
                    phase = "offense_live"
                    ball_hand = rng.choice(("left", "right"))
                    px, py = round(rng.uniform(-11.0, 11.0), 2), round(rng.uniform(14.5, 19.0), 2)
                    dx, dy = None, None
                    sb_land_x, sb_land_y = px, py + 2.0
                elif edge_slot == 2:
                    # Edge case: mid_range_only near the 3pt arc where stepback crosses the arc.
                    goal = "mid_range_only"
                    phase = "offense_live"
                    ball_hand = rng.choice(("left", "right"))
                    px, py = round(rng.uniform(-4.0, 4.0), 2), round(rng.uniform(21.0, 22.8), 2)
                    dx, dy = round(px + 0.5, 2), round(py - 2.5, 2)
                    sb_land_x, sb_land_y = px, py + 3.5  # crosses 23.75 arc -> illegal stepback
                elif edge_slot == 3:
                    # Edge case: three-point spot under mid_range_only -> shoot MUST be masked out.
                    goal = "mid_range_only"
                    phase = "offense_live"
                    ball_hand = rng.choice(("left", "right"))
                    px, py = round(rng.uniform(-8.0, 8.0), 2), round(rng.uniform(24.5, 27.5), 2)
                    dx, dy = None, None  # even wide open, never authorizes a 3pt in mid_range_only!
                    sb_land_x, sb_land_y = px, py + 3.0
                elif edge_slot == 4:
                    phase = "defense_live"
                    ball_hand = "unknown"
                    px, py = round(rng.uniform(-14.0, 14.0), 2), round(rng.uniform(10.0, 24.0), 2)
                    dx, dy = round(px + rng.uniform(-3.0, 3.0), 2), round(py + rng.uniform(-3.0, 3.0), 2)
                    sb_land_x, sb_land_y = px, py
                elif edge_slot == 5:
                    phase = "rebound"
                    ball_hand = "unknown"
                    px, py = round(rng.uniform(-7.0, 7.0), 2), round(rng.uniform(2.0, 11.0), 2)
                    dx, dy = round(px + 2.0, 2), round(py + 1.5, 2)
                    sb_land_x, sb_land_y = px, py
                elif edge_slot == 6:
                    phase = "inbound"
                    ball_hand = "unknown"
                    px, py = round(rng.uniform(-6.0, 6.0), 2), 40.0
                    dx, dy = None, None
                    sb_land_x, sb_land_y = px, py
                elif edge_slot == 7:
                    # Backcourt travel under mid_range_only (allowed movement, disallowed shot).
                    goal = "mid_range_only"
                    phase = "offense_live"
                    ball_hand = rng.choice(("left", "right"))
                    px, py = round(rng.uniform(-10.0, 10.0), 2), 43.0
                    dx, dy = None, None
                    sb_land_x, sb_land_y = px, py + 1.0
                else:
                    phase = "offense_live"
                    ball_hand = rng.choice(("left", "right"))
                    if goal == "three_point_only":
                        px, py = round(rng.uniform(-10.0, 10.0), 2), round(rng.uniform(24.2, 26.5), 2)
                    else:
                        px, py = round(rng.uniform(-13.0, 13.0), 2), round(rng.uniform(14.5, 20.5), 2)
                    if rng.random() < 0.2:
                        dx, dy = None, None
                    else:
                        dx, dy = round(px + rng.uniform(-5.5, 5.5), 2), round(py - rng.uniform(1.5, 6.0), 2)
                    sb_land_x, sb_land_y = px, round(py + 2.5, 2)

                player_zone = classify_zone(px, py)
                sb_zone = classify_zone(sb_land_x, sb_land_y)
                allow_pass = False
                allow_steal = phase == "defense_live" and (r % 2 == 0)
                mask, rejection_reasons = build_eligible_mask(
                    goal=goal,
                    phase=phase,
                    ball_hand=ball_hand,
                    player_zone=player_zone,
                    stepback_landing_zone=sb_zone,
                    dribble_moves_available=True,
                    allow_stepbacks=True,
                    allow_hesitations=True,
                    allow_counters=True,
                    allow_pass=allow_pass,
                    allow_steal=allow_steal,
                )

                def_dist = None if (dx is None or dy is None) else math.hypot(px - dx, py - dy)
                shot_clock_s = round(rng.uniform(2.5, 22.0), 2)
                game_clock_s = round(rng.uniform(10.0, 300.0), 2)
                chosen = _pick_synthetic_action(
                    rng, goal, phase, player_zone, ball_hand, def_dist, shot_clock_s, mask
                )
                chosen_idx = ACTION_TO_INDEX[chosen]
                assert mask[chosen_idx], f"Internal bug: chose ineligible action {chosen}"

                pvx = round(rng.uniform(-6.0, 6.0), 3)
                pvy = round(rng.uniform(-6.0, 6.0), 3)
                dvx = 0.0 if dx is None else round(rng.uniform(-5.0, 5.0), 3)
                dvy = 0.0 if dy is None else round(rng.uniform(-5.0, 5.0), 3)
                balance = round(rng.uniform(0.65, 1.0), 3)

                window = []
                decision_ticks = tick_cursor + sequence_length * step_ticks + 50_000
                for step in range(sequence_length):
                    dt = (sequence_length - 1 - step) * (1.0 / 30.0)
                    cap_ticks = tick_cursor + step * step_ticks
                    avail_ticks = cap_ticks + 45_000  # 4.5 ms processing delay, strictly <= decision_ticks
                    frame_px = px - pvx * dt
                    frame_py = py - pvy * dt
                    frame_dx = None if dx is None else dx - dvx * dt
                    frame_dy = None if dy is None else dy - dvy * dt
                    features = _make_feature_vector(
                        player_x=frame_px,
                        player_y=frame_py,
                        player_vx=pvx,
                        player_vy=pvy,
                        player_conf=0.95,
                        ball_hand=ball_hand,
                        def_x=frame_dx,
                        def_y=frame_dy,
                        def_vx=dvx,
                        def_vy=dvy,
                        def_conf=0.9,
                        shot_clock_s=min(24.0, shot_clock_s + dt),
                        game_clock_s=game_clock_s + dt,
                        obs_age_ms=12.0 + step * 0.5,
                        goal=goal,
                        phase=phase,
                        balance=balance,
                        dribble_ok=True,
                        allow_stepbacks=True,
                        allow_hesitations=True,
                        allow_counters=True,
                        allow_pass=allow_pass,
                        allow_steal=allow_steal,
                    )
                    window.append({
                        "frameId": record_counter * 10 + step,
                        "captureTicks": cap_ticks,
                        "availableTicks": avail_ticks,
                        "features": features,
                    })
                tick_cursor = decision_ticks + step_ticks

                record = {
                    "schemaVersion": SCHEMA_VERSION,
                    "recordId": f"rec_{record_counter:06d}",
                    "gameId": game_id,
                    "sessionId": session_id,
                    "possessionId": possession_id,
                    "split": split,
                    "goal": goal,
                    "phase": phase,
                    "ballHand": ball_hand,
                    "defenderPresent": dx is not None and dy is not None,
                    "sourceType": "synthetic_fixture",
                    "decisionTimestampTicks": decision_ticks,
                    "stopwatchFrequency": freq,
                    "observationWindow": window,
                    "geometry": {
                        "playerXFt": px,
                        "playerYFt": py,
                        "playerZone": player_zone,
                        "landingXFt": px,
                        "landingYFt": py,
                        "landingZone": player_zone,
                        "stepbackLandingXFt": sb_land_x,
                        "stepbackLandingYFt": sb_land_y,
                        "stepbackLandingZone": sb_zone,
                    },
                    "eligibleMask": mask,
                    "chosenAction": chosen,
                    "chosenActionIndex": chosen_idx,
                    "rejectionReasons": rejection_reasons,
                    "outcome": {
                        "result": "make" if (chosen == "shoot" and (def_dist is None or def_dist > 5.0)) else "unresolved",
                        "qualifyingMake": (chosen == "shoot" and not is_out_of_zone_shot(goal, player_zone) and (def_dist is None or def_dist > 5.0)),
                        "separationGainFt": 0.0,
                        "contested": def_dist is not None and def_dist < 4.5,
                        "turnover": False,
                        "rebound": phase == "rebound" and chosen == "rebound",
                        "evidenceSource": "synthetic_fixture",
                    },
                }
                lines.append(json.dumps(record, separators=(",", ":"), sort_keys=True))

        content = ("\n".join(lines) + "\n").encode("utf-8")
        file_path.write_bytes(content)
        splits_meta[split] = {
            "file": filename,
            "sha256": sha256_bytes(content),
            "recordCount": len(lines),
            "gameIds": sorted(game_ids),
            "sessionIds": sorted(session_ids),
        }

    manifest = {
        "schemaVersion": SCHEMA_VERSION,
        "contractId": CONTRACT_ID,
        "datasetId": f"synthetic-seed-{seed}{'-overlap' if overlap_test else ''}",
        "coordinateFrame": COORDINATE_FRAME,
        "featureNames": list(FEATURE_NAMES),
        "featureSpecs": [
            {"name": name, "unit": unit, "description": desc}
            for name, unit, desc in FEATURE_SPECS
        ],
        "actionVocabulary": list(ACTION_VOCABULARY),
        "sequenceLength": sequence_length,
        "seed": seed,
        "synthetic": True,
        "splits": splits_meta,
        "datasetSha256": compute_dataset_sha256(splits_meta, sequence_length),
    }
    manifest_path = out_path / "dataset-manifest.json"
    manifest_path.write_text(json.dumps(manifest, indent=2, sort_keys=True) + "\n", encoding="utf-8")
    return manifest_path


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="NBA 2K27 Autopilot Stage 0 ML contract and synthetic generator.")
    parser.add_argument("--generate-synthetic", type=Path, help="Output directory for synthetic dataset.")
    parser.add_argument("--seed", type=int, default=42, help="Deterministic RNG seed (default: 42).")
    parser.add_argument("--overlap-test", action="store_true", help="Inject game overlap between train and validation for negative audit tests.")
    parser.add_argument("--sequence-length", type=int, default=4, help="Observation sequence length (default: 4).")
    parser.add_argument("--records-per-game", type=int, default=24, help="Synthetic records per game (default: 24).")
    parser.add_argument("--print-schema", action="store_true", help="Print Stage 0 schema summary as JSON.")
    args = parser.parse_args(argv)

    if args.print_schema:
        print(json.dumps({
            "schemaVersion": SCHEMA_VERSION,
            "contractId": CONTRACT_ID,
            "coordinateFrame": COORDINATE_FRAME,
            "featureCount": len(FEATURE_NAMES),
            "featureNames": list(FEATURE_NAMES),
            "actionCount": len(ACTION_VOCABULARY),
            "actionVocabulary": list(ACTION_VOCABULARY),
        }, indent=2))
        return 0

    if args.generate_synthetic is None:
        parser.error("Provide --generate-synthetic <out_dir> or --print-schema")

    manifest_path = generate_synthetic_dataset(
        args.generate_synthetic,
        seed=args.seed,
        overlap_test=args.overlap_test,
        sequence_length=args.sequence_length,
        records_per_game=args.records_per_game,
    )
    print(json.dumps({"generated": str(manifest_path), "overlapTest": args.overlap_test, "seed": args.seed}))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
