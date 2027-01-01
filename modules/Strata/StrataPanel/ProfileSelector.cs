using StrataOps.Core;

namespace StrataPanel;

internal sealed partial class MainForm
{
    private sealed class ProfileItem
    {
        public ProfileEntry Entry { get; }
        public string Display { get; }

        public ProfileItem(ProfileEntry entry)
        {
            Entry = entry;
            string alias = entry.Aliases.Count > 0 ? entry.Aliases[0] : entry.Id;
            string tierMark = IsDaily(entry) ? "" : " [对照]";
            Display = string.IsNullOrWhiteSpace(entry.Label)
                ? $"{alias}{tierMark}"
                : $"{entry.Label}{tierMark}";
        }

        public override string ToString() => Display;
    }

    // ---------- Profiles ----------

    private void LoadProfilesFromDisk()
    {
        try
        {
            registry = store.LoadRegistry();
        }
        catch (FileNotFoundException)
        {
            registry = new ProfileRegistry();
        }
        catch (Exception ex)
        {
            registry = new ProfileRegistry();
            Append($"加载 profiles.json 失败: {ex.Message}", Bad);
        }

        PopulateProfiles(preserveSelection: false);
        if (registry.Profiles.Count == 0)
            Append($"尚未配置 Strata。状态监测仍可用。配置后重新打开面板：{paths.ProfilesConfigPath}", Dim);
        if (!File.Exists(paths.OmpDesktopExe))
            Append("未找到 OMP Studio 桌面端。可用 AGENTHUB_OMP_HOME 指定安装目录。", Dim);
        if (!File.Exists(paths.ComfyLauncherPath))
            Append("未配置 ComfyUI 启动脚本。仍可自动发现本机实例和临时端口。", Dim);
    }

    private void PopulateProfiles(bool preserveSelection)
    {
        string? prevId = preserveSelection ? SelectedProfileId() : null;
        bool includeCompare = chkCompare.Checked;

        var items = registry.Profiles
            .Where(p => includeCompare || IsDaily(p))
            .Select(p => new ProfileItem(p))
            .ToList();

        if (items.Count == 0 && registry.Profiles.Count > 0)
            items = registry.Profiles.Select(p => new ProfileItem(p)).ToList();

        cbProfile.BeginUpdate();
        try
        {
            cbProfile.Items.Clear();
            foreach (var item in items)
                cbProfile.Items.Add(item);

            if (cbProfile.Items.Count == 0)
            {
                cbProfile.Items.Add("尚未配置 Strata");
                cbProfile.SelectedIndex = 0;
                return;
            }

            string targetId = prevId ?? registry.DefaultProfile;
            int selectIdx = 0;
            for (int i = 0; i < items.Count; i++)
            {
                if (string.Equals(items[i].Entry.Id, targetId, StringComparison.OrdinalIgnoreCase))
                {
                    selectIdx = i;
                    break;
                }
            }
            cbProfile.SelectedIndex = selectIdx;
        }
        finally
        {
            cbProfile.EndUpdate();
        }
    }

    private string SelectedProfileId()
    {
        if (cbProfile.SelectedItem is ProfileItem item)
            return item.Entry.Id;
        return string.IsNullOrWhiteSpace(registry.DefaultProfile) ? "" : registry.DefaultProfile;
    }

    private static bool IsDaily(ProfileEntry entry) =>
        !entry.CompareOnly && string.Equals(entry.Tier, "daily", StringComparison.OrdinalIgnoreCase);
}
