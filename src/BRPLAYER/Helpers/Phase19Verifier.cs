using BRPLAYER.Controls;

namespace BRPLAYER.Helpers;

public static class Phase19Verifier
{
    public static string RunAllChecks()
    {
        bool frameKeysOk = PlayerKeyboardRouter.MapPlainKey(PlayerKeyboardRouter.VK_F, true, false) == PlayerShortcutCommand.FrameForward &&
                           PlayerKeyboardRouter.MapPlainKey(PlayerKeyboardRouter.VK_D, true, false) == PlayerShortcutCommand.FrameBackward;
        bool speedKeysOk = PlayerKeyboardRouter.MapPlainKey(PlayerKeyboardRouter.VK_C, true, false) == PlayerShortcutCommand.SpeedUp &&
                           PlayerKeyboardRouter.MapPlainKey(PlayerKeyboardRouter.VK_X, true, false) == PlayerShortcutCommand.SpeedDown &&
                           PlayerKeyboardRouter.MapPlainKey(PlayerKeyboardRouter.VK_Z, true, false) == PlayerShortcutCommand.SpeedReset;
        bool removedPaintKeys = PlayerKeyboardRouter.MapPlainKey(0x53, true, true) is null &&
                                PlayerKeyboardRouter.MapPlainKey(0x41, true, true) is null;
        var track = new SegmentEditorTrack();
        return $"FrameFD:{frameKeysOk} | SpeedCXZ:{speedKeysOk} | PaintKeysRemoved:{removedPaintKeys} | Track:{track is not null}";
    }
}
