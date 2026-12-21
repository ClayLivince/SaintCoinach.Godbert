using System.Security.Cryptography;
using Godbert.Reviews;
using SaintCoinach.Distribution;

namespace Godbert.Workspace;

sealed partial class SettingsPage
{
    Control Sources()
    {
        var p = OwnerWindow.Preferences;
        var paths = p.Paths ?? new PathSettings();
        var catalog = p.Catalog;
        var definitions = CreateTextBox(UiText.Workspace_LocalFolderBlankForGitHub, catalog.LocalFeed);
        var pathFeed = CreateTextBox(UiText.Workspace_SignedFeedURLOrFolder, paths.Location);
        var reviews = CreateTextBox(UiText.Workspace_ReviewDirectory, paths.ReviewRoot);
        var versions = CreateTextBox(UiText.Workspace_HistoryDirectory, p.VersionDirectory);
        var defKey = CreateTextBox(
            catalog.PublicKey == ""
                ? UiText.Workspace_PublicPEMFile
                : UiText.Workspace_TrustedKeyInstalledChooseAFileTo
        );
        var pathKey = CreateTextBox(UiText.Workspace_PublicPEMFile, paths.KeyFile);
        var autoDef = new CheckBox
        {
            Content = UiText.Workspace_AutoUpdateDefinitions,
            IsChecked = catalog.AutoUpdate,
        };
        var autoPaths = new CheckBox
        {
            Content = UiText.Workspace_LegacyPathUpdates,
            IsChecked = paths.AutoUpdate,
        };
        autoPaths.AttachedToVisualTree += (_, _) =>
            autoPaths.IsEnabled = p.Git.Paths == "" && File.Exists(paths.KeyFile);
        Control Field(string title, TextBox box, bool folder = true) =>
            GridWithColumns(
                "164,*,Auto",
                CreateLabel(title, 14),
                box,
                CreateButton(
                    UiText.Common_Browse,
                    () =>
                        RunOperation(async () =>
                        {
                            var file = folder
                                ? await OwnerWindow.ChooseFolder(title)
                                : await OwnerWindow.ChooseFile(title);
                            if (file != null)
                                box.Text = file;
                        })
                )
            );
        string PublicKey(string path)
        {
            var pem = File.ReadAllText(path);
            if (!pem.StartsWith("-----BEGIN PUBLIC KEY-----") || pem.Contains("PRIVATE KEY"))
                throw new InvalidDataException(UiText.Common_SelectAPublicPEMKey);
            using var key = ECDsa.Create();
            key.ImportFromPem(pem);
            return key.ExportSubjectPublicKeyInfoPem();
        }
        void SaveSources()
        {
            var location = definitions.Text?.Trim() ?? "";
            if (location != "" && !Path.IsPathFullyQualified(location))
                throw new ArgumentException(UiText.Workspace_EnterAnAbsoluteDefinitionFolder);
            var review = reviews.Text?.Trim() ?? "";
            var history = versions.Text?.Trim() ?? "";
            if (!Path.IsPathFullyQualified(review) || !Path.IsPathFullyQualified(history))
                throw new ArgumentException(UiText.Workspace_UseAbsoluteDirectoryPaths);
            var nextKey = pathKey.Text?.Trim() ?? "";
            var key = string.IsNullOrWhiteSpace(defKey.Text)
                ? catalog.PublicKey
                : PublicKey(defKey.Text.Trim());
            if (nextKey != "" && nextKey != paths.KeyFile)
            {
                PublicKey(nextKey);
                paths.Cache = Path.Combine(
                    Settings.Folder,
                    "paths",
                    SignedFeed.Digest(File.ReadAllBytes(nextKey))
                );
            }
            catalog.PublicKey = key;
            catalog.LocalFeed = location;
            catalog.AutoUpdate = autoDef.IsChecked == true;
            paths.AutoUpdate = autoPaths.IsChecked == true;
            paths.KeyFile = nextKey;
            paths.ReviewRoot = review;
            paths.Location = pathFeed.Text?.Trim() ?? "";
            p.Paths = paths;
            p.VersionDirectory = history;
            OwnerWindow.ResetIdle();
            p.Save();
            OwnerWindow.SetStatus(UiText.Workspace_SourcesSaved);
        }
        return VerticalStack(
            CreateCard(
                VerticalStack(
                    CreateLabel(UiText.Workspace_DEFINITIONS, 13, Accent),
                    Field(UiText.Workspace_ReleaseFeed, definitions),
                    Field(UiText.Workspace_TrustedKey, defKey, false),
                    autoDef
                )
            ),
            CreateCard(
                VerticalStack(
                    CreateLabel(UiText.Workspace_PATHS, 13, Accent),
                    Field(UiText.Workspace_ReleaseFeed, pathFeed),
                    Field(UiText.Workspace_TrustedKey, pathKey, false),
                    Field(UiText.Workspace_ReviewDirectory, reviews),
                    autoPaths
                )
            ),
            CreateCard(
                VerticalStack(
                    CreateLabel(UiText.Workspace_VERSIONS, 13, Accent),
                    Field(UiText.Workspace_HistoryDirectory, versions)
                )
            ),
            CreateCard(
                HorizontalStack(
                    CreateLabel(UiText.Workspace_IconSetRemarks, 14),
                    CreateButton(
                        UiText.Workspace_ImportIconRemarksJson,
                        () =>
                            RunOperation(async () =>
                            {
                                if (
                                    await OwnerWindow.ChooseFile(UiText.Workspace_LegacyIconRemarksJson)
                                    is not { } file
                                )
                                    return;
                                var added = p.ImportRemarks(file);
                                p.Save();
                                OwnerWindow.SetStatus(string.Format(UiText.Workspace_RemarksImported, added));
                            })
                    )
                )
            ),
            HorizontalStack(
                CreateButton(
                    UiText.Workspace_SaveSources,
                    () =>
                        RunOperation(() =>
                        {
                            SaveSources();
                            return Task.CompletedTask;
                        }),
                    true
                ),
                CreateButton(UiText.Workspace_CopyHistoryPath, () => OwnerWindow.Copy(p.VersionDirectory))
            )
        );
    }
}
