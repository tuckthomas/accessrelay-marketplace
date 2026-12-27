namespace AccessRelayStudio.Packs.Nba2K27;

// File is the action's "file" in moves.json. Hand and direction use -1 left, +1 right.
// Dispatch once per sequence. Report completion only after the script has released its inputs.
internal sealed record NbaMoveRequest(long Sequence, string File, int BallHand, int Direction, CourtPoint Landing)
{
    internal bool QuickStop => File == "auto-quick-stop";
}

internal readonly record struct NbaMoveFeedback(
    bool DribblesAvailable = false, bool QuickStopAvailable = false,
    long CompletedSequence = 0, long CancelledSequence = 0);
