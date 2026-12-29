namespace AccessRelayStudio.Packs.Nba2K27;

internal enum OpenRunScreen { None, FirstPage, SecondPage, Board, Matchup }

// The menus between two games at Open Court Athletics. Positions and shapes come
// from two recorded endings and are the same in both.
internal readonly ref partial struct KingOfCourtScreens
{
    internal readonly record struct MenuWord(int X, int Y, int Width, int Height, ulong Mask);

    private static readonly MenuWord Recap = new(105, 12, 53, 12, 0x2ff7ffd9fdffd6f), Continue = new(384, 188, 48, 10, 0x206f3fffc023000),
        CourtMenu = new(376, 431, 59, 9, 0xa42b42302000), OpenRun = new(62, 14, 66, 11, 0xfbbfbffbffbf000),
        Matchup = new(126, 14, 64, 11, 0xffeffafeeffe040), StartGame = new(128, 421, 48, 9, 0x9df98ff9f041);

    internal static MenuWord[] OpenRunWords(OpenRunScreen screen) => screen switch
    {
        OpenRunScreen.FirstPage or OpenRunScreen.SecondPage => [Recap, Continue],
        OpenRunScreen.Board => [CourtMenu],
        OpenRunScreen.Matchup => [OpenRun, Matchup, StartGame],
        _ => []
    };

    internal OpenRunScreen ReadOpenRun()
    {
        if (Shows(Continue, Ink.White, 10) && Shows(Recap, Ink.White, 10) && Percent(Ink.Dark, 364, 185, 72, 17) > 60)
        {
            // A glow under the title marks the current page.
            bool first = Percent(Ink.White, 248, 31, 32, 2) > 50, second = Percent(Ink.White, 329, 31, 32, 2) > 50;
            return first == second ? OpenRunScreen.None : first ? OpenRunScreen.FirstPage : OpenRunScreen.SecondPage;
        }
        if (Shows(CourtMenu, Ink.Light, 10) && Percent(Ink.Dark, 364, 428, 72, 14) > 38) return OpenRunScreen.Board;
        return Shows(StartGame, Ink.Light, 10) && Shows(OpenRun, Ink.White, 8) && Shows(Matchup, Ink.White, 8)
            ? OpenRunScreen.Matchup : OpenRunScreen.None;
    }

    private bool Shows(MenuWord word, Ink ink, int tolerance) =>
        Word(ink, word.X, word.Y, word.Width, word.Height, word.Mask, tolerance);
}
