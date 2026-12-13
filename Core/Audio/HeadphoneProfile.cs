using System.Text.RegularExpressions;

namespace PersikMusic.Core.Audio;

// Persik listening presets, not measured correction curves. Hardware identifiers:
// https://support.apple.com/en-us/109525
public sealed record HeadphoneProfile(string Id, string Name, string Models, float BassDb,
    float SubBass, float Width, float Stereo, float Height, float Room, float Center, bool SoftenTreble)
{
    public static readonly HeadphoneProfile Classic = new("classic", "AirPods · классический", "",
        1.5f, 1.20f, 1.30f, 1.20f, .60f, .15f, 1.08f, true);

    public static IReadOnlyList<HeadphoneProfile> AppleModels { get; } = Array.AsReadOnly<HeadphoneProfile>([
        new("5", "AirPods 5", "A3531 A3532 A3533 A3439 A3440 A3441", 1.4f, 1.12f, 1.14f, 1.04f, .34f, .07f, 1.06f, false),
        new("4anc", "AirPods 4 (ANC)", "A3056 A3055 A3057", 1.1f, 1.10f, 1.12f, 1.04f, .32f, .06f, 1.06f, true),
        new("4", "AirPods 4", "A3053 A3050 A3054", 1.6f, 1.14f, 1.12f, 1.05f, .32f, .08f, 1.05f, false),
        new("3", "AirPods 3", "A2565 A2564", 1.8f, 1.15f, 1.14f, 1.05f, .35f, .09f, 1.05f, true),
        new("2", "AirPods 2", "A2032 A2031", 2f, 1.16f, 1.10f, 1.04f, .28f, .06f, 1.08f, true),
        new("1", "AirPods 1", "A1523 A1722", 2.1f, 1.17f, 1.08f, 1.03f, .26f, .05f, 1.08f, true),
        new("pro3", "AirPods Pro 3", "A3063 A3064 A3065", .5f, 1.05f, 1.16f, 1.03f, .36f, .06f, 1.05f, true),
        new("pro2", "AirPods Pro 2", "A3047 A3048 A3049 A2931 A2699 A2698", .8f, 1.08f, 1.18f, 1.05f, .38f, .08f, 1.06f, true),
        new("pro1", "AirPods Pro 1", "A2084 A2083", 1f, 1.10f, 1.15f, 1.05f, .35f, .08f, 1.07f, true),
        new("max2", "AirPods Max 2", "A3454", .2f, 1.03f, 1.08f, 1.02f, .24f, .04f, 1.04f, false),
        new("max1", "AirPods Max 1", "A3184 A2096", .4f, 1.04f, 1.10f, 1.03f, .26f, .05f, 1.05f, false),
        Classic
    ]);

    public static HeadphoneProfile ResolveApple(string? preference, string? deviceName)
    {
        if (preference != "auto")
            return AppleModels.FirstOrDefault(p => p.Id == preference) ?? Classic;

        string name = (deviceName ?? "").ToUpperInvariant();
        foreach (Match code in Regex.Matches(name, @"\bA[0-9]{4}\b"))
            foreach (var profile in AppleModels)
                if (profile.Models.Contains(code.Value, StringComparison.Ordinal)) return profile;

        var match = Regex.Match(name, @"\bAIR\s*PODS[\s(\-]*(PRO|MAX)?[\s(\-]*([1-9])(?![0-9])");
        if (!match.Success) return Classic;
        string id = match.Groups[1].Value.ToLowerInvariant() + match.Groups[2].Value;
        if (id == "4" && Regex.IsMatch(name, @"\bANC\b|ACTIVE NOISE CANCELLATION|ШУМОПОДАВЛЕНИ")) id = "4anc";
        return AppleModels.FirstOrDefault(p => p.Id == id) ?? Classic;
    }

    public bool DirectStereo { get; init; }

    public static bool IsVoiceEndpoint(string name) =>
        Regex.IsMatch(name, @"HANDS[ -]?FREE|AG AUDIO|\bHFP\b|ГРОМКАЯ СВЯЗЬ", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool IsHeadphoneMode(string preset) =>
        preset is "headphones" or "airpods" or "jbl" or "microsoft" or "xbox";

    // Bias towards neutral stereo. Keep an unrecognised Windows output unprocessed.
    public static HeadphoneProfile? ForOutput(string preset, string? deviceName)
    {
        string name = (deviceName ?? "").ToUpperInvariant();
        var apple = preset is "airpods" or "headphones" ? ResolveApple("auto", name) : Classic;
        if (preset == "headphones")
        {
            if (name.Contains("JBL") && !name.Contains("SPEAKER") &&
                (Regex.IsMatch(name, @"\bJBL[\s_-]*(TUNE|TOUR|LIVE|WAVE|VIBE|ENDURANCE|QUANTUM|REFLECT|SOUNDGEAR|JR|HEADPHONE|HEADSET)") || Regex.IsMatch(name, "HEADPHONES|HEADSET|ГАРНИТУР|НАУШНИК")))
                preset = "jbl";
            else if (name.Contains("XBOX") && Regex.IsMatch(name, "HEADSET|HEADPHONE|ГАРНИТУР|НАУШНИК"))
                preset = "xbox";
            else if (Regex.IsMatch(name, @"\bSURFACE (HEADPHONES|EARBUDS)|\bMICROSOFT .*HEADSET|ГАРНИТУР.*MICROSOFT"))
                preset = "microsoft";
            else if (apple != Classic || Regex.IsMatch(name, @"\bAIR\s*PODS"))
                preset = "airpods";
            else return null;
        }

        HeadphoneProfile Tune(string label, float bass, float width, float focus, bool soften = false) =>
            new(preset, label, "", bass, 1f, width, 1f, .12f, .015f, focus, soften);

        return preset switch
        {
            "airpods" when apple == Classic || apple.Id == "pro2" =>
                Tune(apple == Classic ? "AirPods" : apple.Name, 0, 1, 1) with { DirectStereo = true },
            "airpods" => apple with
            {
                BassDb = apple.BassDb * .6f, SubBass = 1f, Stereo = 1f,
                Width = 1f + (apple.Width - 1f) * .5f, Height = apple.Height * .5f, Room = apple.Room * .25f
            },
            "jbl" when name.Contains("QUANTUM") => Tune("JBL Quantum", -.6f, 1.09f, 1.06f),
            "jbl" when name.Contains("TOUR") => Tune("JBL Tour", -.3f, 1.03f, 1.02f),
            "jbl" when name.Contains("LIVE") => Tune("JBL Live", -.5f, 1.04f, 1.03f, true),
            "jbl" when name.Contains("TUNE") => Tune("JBL Tune", -.9f, 1.04f, 1.05f, true),
            "jbl" => Tune("JBL · наушники", -.4f, 1.03f, 1.03f),
            "microsoft" when name.Contains("EARBUDS") => Tune("Surface Earbuds", .7f, 1.04f, 1.04f),
            "microsoft" when name.Contains("SURFACE HEADPHONES 2") => Tune("Surface Headphones 2", -.6f, 1.04f, 1.03f, true),
            "microsoft" when name.Contains("SURFACE") => Tune("Surface Headphones", -.4f, 1.03f, 1.04f, true),
            "microsoft" => Tune("Microsoft · гарнитура", .3f, 1.02f, 1.06f, true),
            "xbox" when name.Contains("STEREO") => Tune("Xbox Stereo Headset", -.4f, 1.06f, 1.04f),
            "xbox" when name.Contains("WIRELESS") => Tune("Xbox Wireless Headset", -1.1f, 1.07f, 1.06f, true),
            "xbox" => Tune("Xbox · гарнитура", -.6f, 1.05f, 1.05f),
            _ => null
        };
    }

    internal void Apply(PersikHiFiEngine engine)
    {
        var spatial = engine.AtmosSpatializer;
        spatial.TargetMode = SpatialTargetMode.Headphones;
        spatial.EnableDeSibilance = SoftenTreble;
        spatial.EnableSatellitePresence = spatial.EnableSubsonicProtection = false;
        spatial.SpatialWidth = Width;
        spatial.HeightImmersion = Height;
        spatial.RoomAmbience = Room;
        spatial.CenterClarity = Center;
        spatial.SubBassWeight = SubBass;
        engine.InputGainDb = DirectStereo ? 0 : -1.5f - Math.Max(0, BassDb);
        engine.BassShelfDb = BassDb;
        engine.StereoWidth = Stereo;
        engine.EnableLeveller = !DirectStereo;
        engine.EnableDolbyAtmos = !DirectStereo;
        engine.Mode = DirectStereo ? PersikHiFiEngine.BypassMode.TruePassthrough : PersikHiFiEngine.BypassMode.SoftLossless;
    }
}
