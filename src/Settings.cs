using C3.ModKit;

namespace TextureRoller
{
    // First-party mod-settings framework (see bubbleclamp for the pattern):
    // auto-discovered, persisted to mod_settings/peter.textureroller.ini,
    // Settings UI in the main-menu mod screen. Parallax applies on the next
    // world load: keywords flip on the registered materials in
    // Mod.ApplyParallaxSetting, so no relaunch is needed.
    [ModSettingGroup]
    [ModSettingIdentifier("textureroller")]
    [ModSettingTitle("Texture Roller")]
    public static class Settings
    {
        public const int PARALLAX_OFF = 0;
        public const int PARALLAX_NEAR = 1;
        public const int PARALLAX_FULL = 2;

        [ModSettingTitle("Parallax depth")]
        [ModSettingDescription(
            "Simulated surface depth on textures (grooves, plates, bricks).",
            "Costs GPU time near textured builds; reduce to Near or Off if",
            "framerates drop close to them. Applies on the next world load.")]
        [ModSettingOption("Off", PARALLAX_OFF)]
        [ModSettingOption("Near (half distance)", PARALLAX_NEAR)]
        [ModSettingOption("Full", PARALLAX_FULL)]
        public static ModSetting<int> parallax = new ModSetting<int>(PARALLAX_FULL);

        // Capture aid for the Spherical fly camera. That mode culls the world
        // AND its shadows against frustums that never track the orbiting camera
        // (two separate managed cull buffers), so trees, terrain, and shadows
        // pop in and out as you sweep — the one mode meant for footage glitches.
        // On: Harmony patches replace both per-frame cull recomputes with
        // fully-permissive planes, so the whole world and its shadows draw.
        // FOOTGUN: this disables culling in EVERY camera mode while on, so it
        // costs framerate in normal play too — enable only while capturing.
        // Off by default. See CameraFix.cs (a Spherical-only gate is a TODO).
        public const int CAMFIX_OFF = 0;
        public const int CAMFIX_ON = 1;

        [ModSettingTitle("Fly-camera culling fix (for screenshots)")]
        [ModSettingDescription(
            "Repairs the Spherical fly camera so trees, terrain, and shadows",
            "stop popping as you orbit, for clean 360 capture. Enable only",
            "while capturing: while on it costs framerate in every mode.")]
        [ModSettingOption("Off", CAMFIX_OFF)]
        [ModSettingOption("On", CAMFIX_ON)]
        public static ModSetting<int> cameraFix = new ModSetting<int>(CAMFIX_OFF);
    }
}
