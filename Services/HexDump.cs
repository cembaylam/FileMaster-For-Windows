using System.Text;

namespace FileMaster.Services;

/// <summary>Hex-editor style dump: offset, 16 bytes in hex (8 + 8), decoded text. Used for binary / unknown files.</summary>
public static class HexDump
{
    /// <param name="bytesPerRow">16 normally; 8 when the pane is too narrow for 16 (80 columns vs 46).</param>
    public static string Format(ReadOnlySpan<byte> data, long baseOffset = 0, int bytesPerRow = 16)
    {
        if (data.Length == 0) return "(empty file)";

        var sb = new StringBuilder(data.Length / bytesPerRow * (bytesPerRow * 5 + 14) + 120);

        // header: column numbers and a rule, laid out exactly like the rows below
        sb.Append("Offset    ");
        for (int j = 0; j < bytesPerRow; j++)
        {
            sb.Append(j.ToString("X2")).Append(' ');
            if (j == 7 && bytesPerRow > 8) sb.Append(' ');
        }

        sb.Append("  Decoded text\n");
        sb.Append("--------  ");
        for (int j = 0; j < bytesPerRow; j++)
        {
            sb.Append("-- ");
            if (j == 7 && bytesPerRow > 8) sb.Append(' ');
        }

        sb.Append("  ------------\n");

        for (int i = 0; i < data.Length; i += bytesPerRow)
        {
            sb.Append((baseOffset + i).ToString("X8")).Append("  ");
            for (int j = 0; j < bytesPerRow; j++)
            {
                if (i + j < data.Length) sb.Append(data[i + j].ToString("X2")).Append(' ');
                else sb.Append("   ");
                if (j == 7 && bytesPerRow > 8) sb.Append(' ');
            }

            sb.Append("  ");
            for (int j = 0; j < bytesPerRow && i + j < data.Length; j++)
            {
                byte b = data[i + j];
                sb.Append(b is >= 0x20 and <= 0x7E ? (char)b : '.');
            }

            sb.Append('\n');
        }

        return sb.ToString();
    }
}
