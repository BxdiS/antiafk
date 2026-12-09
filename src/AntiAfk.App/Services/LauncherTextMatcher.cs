using AntiAfk.Core.Vision;

namespace AntiAfk.App.Services;

/// <summary>
/// Finds the launcher heading and the play button associated with its row. This deliberately
/// matches only the short, stable UI strings needed by auto-login rather than introducing a
/// general OCR dependency into the single-file app.
/// </summary>
internal static class LauncherTextMatcher
{
    private const string LastPlayed = "ЗАХОДИЛИВПОСЛЕДНИЙРАЗ";
    // 5x7 uppercase Cyrillic glyphs, row-major. The launcher's font is anti-aliased, so the
    // matcher samples luminance and tolerates a small number of differing cells.
    private static readonly IReadOnlyDictionary<char, string[]> Glyphs = new Dictionary<char, string[]>
    {
        ['А'] = ["01110", "10001", "10001", "11111", "10001", "10001", "10001"],
        ['В'] = ["11110", "10001", "10001", "11110", "10001", "10001", "11110"],
        ['Г'] = ["11111", "10000", "10000", "10000", "10000", "10000", "10000"],
        ['Д'] = ["00110", "01010", "01010", "01010", "10010", "11111", "10001"],
        ['Е'] = ["11111", "10000", "10000", "11110", "10000", "10000", "11111"],
        ['З'] = ["01111", "10000", "10000", "01110", "10000", "10000", "01111"],
        ['Н'] = ["10001", "10001", "10001", "11111", "10001", "10001", "10001"],
        ['И'] = ["10001", "10011", "10101", "10101", "11001", "10001", "10001"],
        ['Й'] = ["01010", "00100", "10001", "10011", "10101", "11001", "10001"],
        ['Л'] = ["00111", "01001", "01001", "01001", "10001", "10001", "10001"],
        ['О'] = ["01110", "10001", "10001", "10001", "10001", "10001", "01110"],
        ['П'] = ["11111", "10001", "10001", "10001", "10001", "10001", "10001"],
        ['Р'] = ["11110", "10001", "10001", "11110", "10000", "10000", "10000"],
        ['С'] = ["01111", "10000", "10000", "10000", "10000", "10000", "01111"],
        ['Т'] = ["11111", "00100", "00100", "00100", "00100", "00100", "00100"],
        ['Х'] = ["10001", "10001", "01010", "00100", "01010", "10001", "10001"],
        ['Ь'] = ["10000", "10000", "10000", "11110", "10001", "10001", "11110"],
        ['Ы'] = ["10001", "10001", "10001", "11101", "10101", "10101", "11101"],
    };

    public static (int X, int Y)? FindLastPlayedHeading(PixelGrid image)
    {
        var match = FindText(image, LastPlayed, 5, 7, 1, 3, 1, 0.20, 0.12);
        return match is null ? null : (match.Value.X, match.Value.Y + match.Value.Height / 2);
    }

    public static (int X, int Y)? FindPlayButton(PixelGrid image, int headingY)
    {
        // A play control is a compact, light rounded rectangle at the right edge of the row.
        // Detect its bright fill rather than its tiny caption, which is less stable under scaling.
        var rowTop = headingY + 7;
        var rowBottom = Math.Min(image.Height, headingY + 58);
        var searchLeft = image.Width / 2;
        var best = (X: 0, Y: 0, Score: 0.0);

        for (var y = rowTop; y + 8 < rowBottom; y++)
        for (var x = searchLeft; x + 20 < image.Width; x++)
        {
            var bright = 0;
            var count = 0;
            for (var sampleY = 0; sampleY < 9; sampleY += 2)
            for (var sampleX = 0; sampleX < 21; sampleX += 2)
            {
                var (r, g, b) = image[x + sampleX, y + sampleY];
                if (PixelGrid.Luminance(r, g, b) >= 75)
                {
                    bright++;
                }
                count++;
            }

            var score = bright / (double)count;
            if (score > best.Score)
            {
                best = (x, y, score);
            }
        }

        return best.Score < 0.48 ? null : (image.ToScreenX(best.X + 10), image.ToScreenY(best.Y + 4));
    }

    private static (int X, int Y, int Width, int Height)? FindText(
        PixelGrid image,
        string text,
        int glyphWidth,
        int glyphHeight,
        int minScale,
        int maxScale,
        int spacing,
        double maxErrorRatio,
        double minCoverage,
        int minY = 0,
        int maxY = int.MaxValue)
    {
        var bestScore = double.MaxValue;
        (int X, int Y, int Width, int Height)? best = null;

        for (var scale = minScale; scale <= maxScale; scale++)
        {
            var charAdvance = (glyphWidth + 1) * scale;
            var textWidth = text.Length * charAdvance - scale;
            var textHeight = glyphHeight * scale;
            var bottom = Math.Min(image.Height - textHeight, maxY - textHeight / 2);
            var startY = Math.Max(0, minY - textHeight / 2);

            for (var y = startY; y <= bottom; y += Math.Max(1, scale / 2))
            for (var x = 0; x <= image.Width - textWidth; x += Math.Max(1, scale / 2))
            {
                var errors = 0;
                var sampled = 0;
                var lit = 0;

                for (var index = 0; index < text.Length && errors <= sampled * maxErrorRatio; index++)
                {
                    if (!Glyphs.TryGetValue(text[index], out var glyph))
                    {
                        return null;
                    }

                    for (var gy = 0; gy < glyphHeight; gy++)
                    for (var gx = 0; gx < glyphWidth; gx++)
                    {
                        var expected = glyph[gy][gx] == '1';
                        var px = x + index * charAdvance + gx * scale + scale / 2;
                        var py = y + gy * scale + scale / 2;
                        var (r, g, b) = image[px, py];
                        var actual = PixelGrid.Luminance(r, g, b) >= 150;
                        if (actual) lit++;
                        sampled++;
                        if (actual != expected) errors++;
                    }
                }

                var coverage = sampled == 0 ? 0 : lit / (double)sampled;
                var errorRatio = errors / (double)sampled;
                if (errorRatio > maxErrorRatio || coverage < minCoverage)
                {
                    continue;
                }

                var score = errorRatio;
                if (score < bestScore)
                {
                    bestScore = score;
                    best = (x, y, textWidth, textHeight);
                }
            }
        }

        return best;
    }
}
