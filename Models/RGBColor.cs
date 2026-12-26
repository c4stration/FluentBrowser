namespace FluentBrowser;

public struct RGBColor
{
    public byte R;
    public byte G;
    public byte B;

    public RGBColor(byte r, byte g, byte b)
    {
        R = r;
        G = g;
        B = b;
    }

    public static RGBColor Default => new(26, 26, 26);
}
