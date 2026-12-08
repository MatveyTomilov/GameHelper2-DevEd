using System.Numerics;
using ImGuiNET;

namespace CampaignGearAdvisor;

internal static class MarkerRenderer
{
    internal static void Draw(ImDrawListPtr draw, Vector2 position, Vector2 room, Change change, AdvisorSettings settings)
    {
        Span<double?> metrics = stackalloc double?[3];
        int count = 0;
        if (settings.Dps) metrics[count++] = change.Dps;
        int ehpIndex = count;
        if (settings.Ehp) metrics[count++] = change.Ehp;
        if (settings.Ms) metrics[count++] = change.Ms;
        if (count == 0) return;
        float s = Math.Clamp(settings.Size, 6, 30);
        bool vertical = settings.Percent && room.X < count * (4 * s + 3);
        float inset = 2;
        float flag = change.Restricted ? s * .8f : 0;
        if (!vertical) s = Math.Clamp((room.X - 2 * inset - flag) / count - 2, 5, s);
        if (vertical) s = Math.Clamp((room.Y - 2 * inset) / count - 1, 5, s);
        bool ShowPercent(int index) => settings.Percent && !(settings.Ehp && index == ehpIndex && change.EhpDirectionOnly);
        float RowWidth(int index, double? val) => s + 3 + (ShowPercent(index) && val.HasValue ? s * .6f * Percent(val.Value).Length : 0);
        float width = 0;
        for (int i = 0; i < count; i++) width = vertical ? Math.Max(width, RowWidth(i, metrics[i])) : width + RowWidth(i, metrics[i]);
        var end = position + new Vector2(2 * inset + width + flag, 2 * inset + (vertical ? count : 1) * (s + 1));
        draw.AddRectFilled(position, end, 0xF5191716, 3);
        draw.AddRect(position, end, 0xDFB2A99F, 3, ImDrawFlags.None, 1);
        var at = position + new Vector2(inset);
        for (int i = 0; i < count; i++)
        {
            double? v = metrics[i];
            int dir = v is not double value || !double.IsFinite(value) ? 2 : Math.Abs(value) < Math.Max(.000001, settings.Threshold) ? 0 : Math.Sign(value);
            uint color = dir switch { 1 => 0xFF76FF75, -1 => 0xFF7774FF, _ => 0xFFE0DFDC };
            var mid = at + new Vector2(s / 2, s / 2);
            if (dir == 2) draw.AddText(ImGui.GetFont(), s + 2, at + new Vector2(s * .18f, -1), color, "?");
            else if (dir == 0) draw.AddRectFilled(mid - new Vector2(s * .32f, s * .09f), mid + new Vector2(s * .32f, s * .09f), color, 1);
            else
            {
                float y = -dir * s * .45f;
                var basePoint = mid - new Vector2(0, y * .05f);
                draw.AddTriangleFilled(mid + new Vector2(0, y), basePoint - new Vector2(s * .41f, 0), basePoint + new Vector2(s * .41f, 0), color);
                draw.AddRectFilled(mid - new Vector2(s * .13f, dir < 0 ? s * .42f : 0), mid + new Vector2(s * .13f, dir > 0 ? s * .42f : 0), color);
            }
            if (ShowPercent(i) && v is double numeric && double.IsFinite(numeric))
                draw.AddText(ImGui.GetFont(), s, at + new Vector2(s + 1, 0), color, Percent(numeric));
            if (vertical) at.Y += s + 1; else at.X += RowWidth(i, v);
        }
        if (change.Restricted) draw.AddText(ImGui.GetFont(), s + 2, new Vector2(end.X - flag - 2, position.Y + 1), 0xFF34D9FF, "!");
    }
    private static string Percent(double value) => Math.Round(value).ToString("+0;-0;0") + "%";
}
