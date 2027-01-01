#if HUB_READONLY && !HUB_ELEVATED_CHECK
#pragma warning disable 8600, 8601, 8602, 8603, 8604, 8618, 8625
#endif
using System;
using System.IO;
using System.Security;
using Microsoft.Win32;

namespace AdminLauncher
{
    // Stored machine settings can differ from the tokens of processes already running.
    internal enum UacSetting { Unknown, Disabled, SilentAdmins, PromptPolicy }

    internal static class UacPolicy
    {
        private const string KeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System";

        internal static UacSetting Classify(object enabled, object adminPrompt)
        {
            if (!(enabled is int)) return UacSetting.Unknown;
            if ((int)enabled == 0) return UacSetting.Disabled;
            if ((int)enabled != 1 || !(adminPrompt is int)) return UacSetting.Unknown;
            int value = (int)adminPrompt;
            if (value == 0) return UacSetting.SilentAdmins;
            return value >= 1 && value <= 5 ? UacSetting.PromptPolicy : UacSetting.Unknown;
        }

        internal static UacSetting Read()
        {
            try
            {
                RegistryView view = Environment.Is64BitOperatingSystem
                    ? RegistryView.Registry64 : RegistryView.Registry32;
                using (var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                using (var key = machine.OpenSubKey(KeyPath, false))
                {
                    if (key == null) return UacSetting.Unknown;
                    return Classify(key.GetValue("EnableLUA", null, RegistryValueOptions.DoNotExpandEnvironmentNames),
                        key.GetValue("ConsentPromptBehaviorAdmin", null, RegistryValueOptions.DoNotExpandEnvironmentNames));
                }
            }
            catch (UnauthorizedAccessException) { return UacSetting.Unknown; }
            catch (SecurityException) { return UacSetting.Unknown; }
            catch (IOException) { return UacSetting.Unknown; }
        }
    }
}
