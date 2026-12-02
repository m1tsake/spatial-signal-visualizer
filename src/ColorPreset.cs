using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace SpaceSignal
{
    internal sealed class ColorPreset
    {
        public static readonly ColorPreset[] All =
        {
            new ColorPreset("暖陶", 0x863F32, 0x3B2C40, 0x63404C, 0x904B47, 0xB76750, 0xD79066, 0xF4C79E),
            new ColorPreset("海蓝", 0x2E6385, 0x203563, 0x2C5090, 0x326EAA, 0x4399C1, 0x73C1D2, 0xBAE7E3),
            new ColorPreset("青绿金", 0x337751, 0x323574, 0x3658A3, 0x2879B4, 0x269BAE, 0x45BEA0, 0xA3D26D, 0xF4D56D),
            new ColorPreset("紫霞", 0x77477F, 0x302346, 0x50346C, 0x744A91, 0xA768AD, 0xD591CB, 0xF8C2DC),
            new ColorPreset("灰阶", 0x515651, 0x272925, 0x4B4E48, 0x72746D, 0x9A9C92, 0xC1C3B9, 0xEDEDE5),

            // Sampled from Matplotlib 3.10.8. The segmented maps retain their original breakpoints.
            // Viridis, Plasma, Inferno and Magma are by the BIDS colormap contributors (CC0).
            new ColorPreset("Viridis", 0x236C66,
                0x440154, 0x470D60, 0x48186A, 0x482374, 0x472D7B, 0x453681, 0x424086, 0x3F4989,
                0x3B528B, 0x375A8D, 0x33638D, 0x2F6A8E, 0x2C728E, 0x297A8E, 0x26818E, 0x23898E,
                0x21908C, 0x1F988B, 0x1F9F88, 0x21A685, 0x28AE80, 0x31B57B, 0x3EBC74, 0x4CC26C,
                0x5DC963, 0x6ECE58, 0x82D34C, 0x96D83F, 0xABDC32, 0xC0DF24, 0xD5E21A, 0xEAE51A,
                0xFDE725),
            new ColorPreset("Plasma", 0x862799,
                0x0D0887, 0x220690, 0x310596, 0x3F049C, 0x4C02A1, 0x5901A5, 0x6600A7, 0x7201A8,
                0x7E03A8, 0x8909A6, 0x9511A2, 0x9F1A9C, 0xA92396, 0xB22C8E, 0xBB3587, 0xC33E80,
                0xCB4778, 0xD25071, 0xD9596A, 0xE06263, 0xE66C5C, 0xEB7555, 0xF07F4F, 0xF48A48,
                0xF89441, 0xFB9F3A, 0xFDAB33, 0xFEB72D, 0xFDC328, 0xFCD025, 0xF9DD25, 0xF5EB27,
                0xF0F921),
            new ColorPreset("Inferno", 0x96314C,
                0x000004, 0x040312, 0x0B0724, 0x150B37, 0x210C4A, 0x2E0A5A, 0x3C0965, 0x4A0C6B,
                0x57106D, 0x63146E, 0x70196E, 0x7D1E6D, 0x89226A, 0x962766, 0xA32B61, 0xAF315C,
                0xBB3755, 0xC63E4D, 0xD14644, 0xDB4F3B, 0xE35932, 0xEB6528, 0xF1711E, 0xF67F14,
                0xF98D0A, 0xFB9C06, 0xFCAB0F, 0xFBBA1F, 0xF9CA32, 0xF5D949, 0xF2E865, 0xF3F586,
                0xFCFFA4),
            new ColorPreset("Magma", 0x80326D,
                0x000004, 0x030311, 0x0A0822, 0x130D33, 0x1D1146, 0x28115A, 0x36106A, 0x430F76,
                0x50127C, 0x5D177F, 0x691C81, 0x762181, 0x822681, 0x8F2A81, 0x9C2E7F, 0xA9327D,
                0xB63779, 0xC33B75, 0xCF4170, 0xDB486A, 0xE65163, 0xEE5C5E, 0xF5695C, 0xF9785D,
                0xFB8761, 0xFD9668, 0xFEA571, 0xFEB47B, 0xFEC387, 0xFED194, 0xFDE0A2, 0xFCEEB0,
                0xFCFDBF),
            // Cividis: Jamie R. Nuñez, Christopher R. Anderton and Ryan S. Renslow (CC0).
            new ColorPreset("Cividis", 0x555F74,
                0x00224E, 0x00285B, 0x002E6A, 0x043371, 0x1A386F, 0x273E6E, 0x32436D, 0x3B496C,
                0x434E6C, 0x4B546C, 0x52596D, 0x5A5F6E, 0x61656F, 0x686A71, 0x6F7073, 0x757676,
                0x7C7B78, 0x848179, 0x8B8778, 0x938D78, 0x9B9376, 0xA39A75, 0xABA072, 0xB3A670,
                0xBBAD6C, 0xC3B469, 0xCCBA64, 0xD4C15F, 0xDDC958, 0xE6D051, 0xEFD748, 0xF8DF3C,
                0xFEE838),
            // Turbo: Anton Mikhailov, Copyright 2019 Google LLC (Apache-2.0).
            new ColorPreset("Turbo", 0x3C4F9E,
                0x30123B, 0x392A73, 0x4040A1, 0x4456C7, 0x466BE3, 0x467FF6, 0x4293FF, 0x37A7FA,
                0x29BBEC, 0x1DCDD8, 0x18DCC3, 0x1EE8B0, 0x31F299, 0x4CF97E, 0x6BFD64, 0x8AFF4D,
                0xA3FD3C, 0xB8F735, 0xCCED34, 0xDEE037, 0xEDD03A, 0xF8C03A, 0xFDAE35, 0xFE982C,
                0xFB8022, 0xF56817, 0xEC520F, 0xE04009, 0xD23105, 0xC02302, 0xAC1701, 0x950D01,
                0x7A0403),
            new ColorPreset("Jet", 0x315B9B,
                new[] { 0f, 0.11f, 0.125f, 0.34f, 0.35f, 0.375f, 0.64f, 0.65f, 0.66f, 0.89f, 0.91f, 1f },
                0x000080, 0x0000FF, 0x0000FF, 0x00DBFF, 0x00E5F7, 0x15FFE2, 0xEFFF08, 0xF7F600,
                0xFFEC00, 0xFF1300, 0xE80000, 0x800000),
            new ColorPreset("Hot", 0xAC451E, new[] { 0f, 0.365079f, 0.746032f, 1f },
                0x0B0000, 0xFF0000, 0xFFFF00, 0xFFFFFF),
            // Coolwarm: Kenneth Moreland's blue-to-red diverging map.
            new ColorPreset("Coolwarm", 0x425FAC,
                0x3B4CC0, 0x445ACC, 0x4D68D7, 0x5775E1, 0x6282EA, 0x6C8EF1, 0x779AF7, 0x82A5FB,
                0x8DB0FE, 0x98B9FF, 0xA3C2FF, 0xAEC9FD, 0xB8D0F9, 0xC2D5F4, 0xCCD9EE, 0xD5DBE6,
                0xDDDDDD, 0xE5D8D1, 0xECD3C5, 0xF1CCB9, 0xF5C4AD, 0xF7BBA0, 0xF7B194, 0xF7A687,
                0xF49A7B, 0xF18D6F, 0xEC7F63, 0xE57058, 0xDE604D, 0xD55042, 0xCB3E38, 0xC0282F,
                0xB40426),
            new ColorPreset("Terrain", 0x46734B, new[] { 0f, 0.15f, 0.25f, 0.5f, 0.75f, 1f },
                0x333399, 0x0099FF, 0x00CC66, 0xFFFF99, 0x805C54, 0xFFFFFF)
        };

        private readonly Color[] colors;
        private readonly float[] positions;
        private readonly ColorBlend horizontal;
        private readonly ColorBlend vertical;

        public readonly string Name;
        public readonly Color Trace;

        private ColorPreset(string name, int trace, params int[] stops)
            : this(name, trace, null, stops)
        {
        }

        private ColorPreset(string name, int trace, float[] positions, params int[] stops)
        {
            Name = name;
            Trace = Theme.Hex(trace);
            this.positions = positions;
            colors = Array.ConvertAll(stops, Theme.Hex);
            horizontal = MakeBlend(false);
            vertical = MakeBlend(true);
        }

        public static ColorPreset CreateCustom(Color low, Color middle, Color high)
        {
            Color trace = middle;
            while (Theme.OverHeat(trace).ToArgb() != Color.White.ToArgb())
                trace = Theme.Mix(trace, Theme.Text, 0.40);

            return new ColorPreset("自定义", trace.ToArgb(), low.ToArgb(), middle.ToArgb(), high.ToArgb());
        }

        public Color At(double unit)
        {
            if (!(unit > 0))
                return colors[0];
            if (unit >= 1)
                return colors[colors.Length - 1];

            if (positions != null)
            {
                int stop = Array.BinarySearch(positions, (float)unit);
                if (stop >= 0)
                    return colors[stop];
                int next = ~stop;
                double progress = (unit - positions[next - 1]) / (positions[next] - positions[next - 1]);
                return Theme.Mix(colors[next - 1], colors[next], progress);
            }

            double slot = unit * (colors.Length - 1);
            int index = Math.Min(colors.Length - 2, (int)slot);
            return Theme.Mix(colors[index], colors[index + 1], slot - index);
        }

        public void DrawGradient(Graphics graphics, Rectangle bounds, bool highAtTop = false)
        {
            if (bounds.Width < 1 || bounds.Height < 1)
                return;
            using (var brush = new LinearGradientBrush(bounds, colors[0], colors[colors.Length - 1],
                highAtTop ? LinearGradientMode.Vertical : LinearGradientMode.Horizontal))
            {
                brush.InterpolationColors = highAtTop ? vertical : horizontal;
                graphics.FillRectangle(brush, bounds);
            }
        }

        private ColorBlend MakeBlend(bool reverse)
        {
            int last = colors.Length - 1;
            var blend = new ColorBlend(colors.Length);
            for (int index = 0; index <= last; index++)
            {
                blend.Positions[index] = positions == null ? index / (float)last
                    : reverse ? 1 - positions[last - index] : positions[index];
                blend.Colors[index] = colors[reverse ? last - index : index];
            }
            return blend;
        }
    }
}
