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
    }
}
