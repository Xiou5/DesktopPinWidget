using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using Microsoft.Win32;

namespace DesktopPinWidget.Models
{
    public enum PlacementMode
    {
        Free = 0,
        DesktopIconGrid = 1
    }

    public enum LayerMode
    {
        DesktopBottom = 0,
        AlwaysOnTop = 1,
        WallpaperBackground = 2
    }

    public enum GridResizeStrategy
    {
        AutoAdaptGrid = 0, // Strategy A: adapt M x N cells to match image aspect ratio
        FixedGrid = 1      // Strategy B: keep fixed M x N cells, uniform-fit image inside
    }

    public enum ImageFitMode
    {
        Fit = 0,      // 适应（等比完整显示）
        Fill = 1,     // 填充（等比铺满裁剪）
        Stretch = 2,  // 拉伸（拉伸填满）
        Tile = 3,     // 平铺（原尺寸平铺）
        Center = 4    // 居中（原尺寸居中）
    }

    [DataContract]
    public class PinWidgetConfig
    {
        [DataMember] public string Id { get; set; }
        [DataMember] public string SingleImagePath { get; set; }
        [DataMember] public string PausedImagePath { get; set; }
        [DataMember] public string LastImagePath { get; set; }
        [DataMember] public string FolderPath { get; set; }
        [DataMember] public bool IncludeSubfolders { get; set; }
        [DataMember] public int IntervalSeconds { get; set; } // 0 = manual
        [DataMember] public bool IsPaused { get; set; }
        [DataMember] public bool EnableFadeTransition { get; set; }

        [DataMember] public PlacementMode PlacementMode { get; set; }
        [DataMember] public LayerMode LayerMode { get; set; }
        [DataMember] public GridResizeStrategy GridResizeStrategy { get; set; }

        // Free mode geometry (WPF DIPs, screen coordinates)
        [DataMember] public double Left { get; set; }
        [DataMember] public double Top { get; set; }
        [DataMember] public double BaseLongEdge { get; set; }
        [DataMember] public bool FixedFrameSize { get; set; }
        [DataMember] public bool FilterSimilarAspectRatio { get; set; }
        [DataMember] public double FixedWidth { get; set; }
        [DataMember] public double FixedHeight { get; set; }

        // Desktop icon grid mode geometry (grid cell coordinates)
        [DataMember] public string MonitorDeviceName { get; set; }
        [DataMember] public int GridCol { get; set; }
        [DataMember] public int GridRow { get; set; }
        [DataMember] public int GridCols { get; set; }
        [DataMember] public int GridRows { get; set; }
        [DataMember] public bool AvoidDesktopIcons { get; set; }
        [DataMember] public double GridIconSpacing { get; set; }
        [DataMember] public int GridEdgeOffsetX { get; set; }
        [DataMember] public int GridEdgeOffsetY { get; set; }

        // Visual & interaction state
        [DataMember] public double Opacity { get; set; }
        [DataMember] public double CornerRadius { get; set; }
        [DataMember] public ImageFitMode ImageFitMode { get; set; }
        [DataMember] public bool IsLocked { get; set; }
        [DataMember] public bool IsClickThrough { get; set; }
        [DataMember] public bool DoubleClickToClose { get; set; }

        public static PinWidgetConfig CreateDefault(int index)
        {
            return new PinWidgetConfig
            {
                Id = Guid.NewGuid().ToString("N"),
                SingleImagePath = string.Empty,
                PausedImagePath = string.Empty,
                LastImagePath = string.Empty,
                FolderPath = string.Empty,
                IncludeSubfolders = false,
                IntervalSeconds = 60,
                IsPaused = false,
                EnableFadeTransition = true,
                PlacementMode = PlacementMode.Free,
                LayerMode = LayerMode.DesktopBottom,
                GridResizeStrategy = GridResizeStrategy.AutoAdaptGrid,
                Left = 120 + (index * 40),
                Top = 120 + (index * 40),
                BaseLongEdge = 320,
                FixedFrameSize = false,
                FilterSimilarAspectRatio = false,
                FixedWidth = 320,
                FixedHeight = 240,
                MonitorDeviceName = string.Empty,
                GridCol = 2 + (index * 3),
                GridRow = 1,
                GridCols = 3,
                GridRows = 3,
                AvoidDesktopIcons = true,
                GridIconSpacing = 10.0,
                GridEdgeOffsetX = 0,
                GridEdgeOffsetY = 0,
                Opacity = 1.0,
                CornerRadius = 16.0,
                ImageFitMode = ImageFitMode.Fit,
                IsLocked = false,
                IsClickThrough = false,
                DoubleClickToClose = false
            };
        }

        public PinWidgetConfig CloneForNew(int offsetIndex)
        {
            return new PinWidgetConfig
            {
                Id = Guid.NewGuid().ToString("N"),
                SingleImagePath = this.SingleImagePath,
                PausedImagePath = this.PausedImagePath,
                LastImagePath = this.LastImagePath,
                FolderPath = this.FolderPath,
                IncludeSubfolders = this.IncludeSubfolders,
                IntervalSeconds = this.IntervalSeconds,
                IsPaused = this.IsPaused,
                EnableFadeTransition = this.EnableFadeTransition,
                PlacementMode = this.PlacementMode,
                LayerMode = this.LayerMode,
                GridResizeStrategy = this.GridResizeStrategy,
                Left = this.Left + 36,
                Top = this.Top + 36,
                BaseLongEdge = this.BaseLongEdge,
                FixedFrameSize = this.FixedFrameSize,
                FilterSimilarAspectRatio = this.FilterSimilarAspectRatio,
                FixedWidth = this.FixedWidth,
                FixedHeight = this.FixedHeight,
                MonitorDeviceName = this.MonitorDeviceName,
                GridCol = this.GridCol + 1,
                GridRow = this.GridRow + 1,
                GridCols = this.GridCols,
                GridRows = this.GridRows,
                AvoidDesktopIcons = this.AvoidDesktopIcons,
                GridIconSpacing = this.GridIconSpacing,
                GridEdgeOffsetX = this.GridEdgeOffsetX,
                GridEdgeOffsetY = this.GridEdgeOffsetY,
                Opacity = this.Opacity,
                CornerRadius = this.CornerRadius,
                ImageFitMode = this.ImageFitMode,
                IsLocked = false,
                IsClickThrough = false,
                DoubleClickToClose = this.DoubleClickToClose
            };
        }
    }

    [DataContract]
    public class AppConfig
    {
        [DataMember] public bool AllHidden { get; set; }
        [DataMember] public bool DisableGridOccupancy { get; set; }
        [DataMember] public List<PinWidgetConfig> Widgets { get; set; }

        public bool GridOccupancyEnabled
        {
            get { return !DisableGridOccupancy; }
            set { DisableGridOccupancy = !value; }
        }

        public AppConfig()
        {
            Widgets = new List<PinWidgetConfig>();
        }
    }

    public static class ConfigStore
    {
        private const string SettingsRegPath = @"Software\DesktopPinWidget";
        private const string RegKeyConfigPath = "ConfigPath";
        private const string RegKeyAutoSave = "AutoSaveEnabled";
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        private static string _cachedCustomConfigPath;
        private static bool _customConfigPathLoaded;
        private static bool? _cachedAutoSave;

        public static string DefaultConfigFilePath
        {
            get
            {
                string baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                return Path.Combine(Path.Combine(baseDir, "DesktopPinWidget"), "config.json");
            }
        }

        public static string ConfigFilePath
        {
            get
            {
                if (!_customConfigPathLoaded)
                {
                    try
                    {
                        using (RegistryKey key = Registry.CurrentUser.OpenSubKey(SettingsRegPath, false))
                        {
                            if (key != null)
                            {
                                _cachedCustomConfigPath = key.GetValue(RegKeyConfigPath) as string;
                            }
                        }
                    }
                    catch
                    {
                    }
                    _customConfigPathLoaded = true;
                }
                return !string.IsNullOrEmpty(_cachedCustomConfigPath) ? _cachedCustomConfigPath : DefaultConfigFilePath;
            }
        }

        public static string ConfigDirectory
        {
            get
            {
                string dir = Path.GetDirectoryName(ConfigFilePath);
                return string.IsNullOrEmpty(dir) ? Path.GetDirectoryName(DefaultConfigFilePath) : dir;
            }
        }

        public static void SetCustomConfigPath(string filePath)
        {
            _cachedCustomConfigPath = filePath;
            _customConfigPathLoaded = true;
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(SettingsRegPath))
                {
                    if (key == null) return;
                    if (string.IsNullOrEmpty(filePath))
                    {
                        key.DeleteValue(RegKeyConfigPath, false);
                    }
                    else
                    {
                        key.SetValue(RegKeyConfigPath, filePath);
                    }
                }
            }
            catch
            {
            }
        }

        public static bool IsAutoSaveEnabled()
        {
            if (_cachedAutoSave.HasValue)
            {
                return _cachedAutoSave.Value;
            }
            bool result = true;
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(SettingsRegPath, false))
                {
                    if (key != null)
                    {
                        object val = key.GetValue(RegKeyAutoSave);
                        if (val != null)
                        {
                            result = Convert.ToInt32(val) != 0;
                        }
                    }
                }
            }
            catch
            {
            }
            _cachedAutoSave = result;
            return result;
        }

        public static void SetAutoSaveEnabled(bool enabled)
        {
            _cachedAutoSave = enabled;
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(SettingsRegPath))
                {
                    if (key != null)
                    {
                        key.SetValue(RegKeyAutoSave, enabled ? 1 : 0, RegistryValueKind.DWord);
                    }
                }
            }
            catch
            {
            }
        }

        public static AppConfig Load()
        {
            AppConfig cfg;
            string err;
            return TryLoadFrom(ConfigFilePath, out cfg, out err) ? cfg : new AppConfig();
        }

        public static bool TryLoadFrom(string filePath, out AppConfig result, out string errorMessage)
        {
            result = new AppConfig();
            errorMessage = null;
            try
            {
                if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                {
                    errorMessage = "配置文件不存在";
                    return false;
                }

                byte[] bytes = File.ReadAllBytes(filePath);
                // Strip UTF-8 BOM (EF BB BF) if present so DataContractJsonSerializer parses reliably
                int offset = 0;
                if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                {
                    offset = 3;
                }

                using (MemoryStream ms = new MemoryStream(bytes, offset, bytes.Length - offset))
                {
                    DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(AppConfig));
                    AppConfig cfg = serializer.ReadObject(ms) as AppConfig;
                    if (cfg == null)
                    {
                        errorMessage = "配置文件内容为空";
                        return false;
                    }
                    if (cfg.Widgets == null)
                    {
                        cfg.Widgets = new List<PinWidgetConfig>();
                    }
                    foreach (PinWidgetConfig w in cfg.Widgets)
                    {
                        Sanitize(w);
                    }
                    result = cfg;
                    return true;
                }
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
                return false;
            }
        }

        public static string ReadRawSnapshot()
        {
            try
            {
                return File.Exists(ConfigFilePath) ? File.ReadAllText(ConfigFilePath, Utf8NoBom) : null;
            }
            catch
            {
                return null;
            }
        }

        public static void RestoreRawSnapshot(string rawJson)
        {
            try
            {
                if (rawJson == null)
                {
                    if (File.Exists(ConfigFilePath))
                    {
                        File.Delete(ConfigFilePath);
                    }
                    return;
                }

                if (!Directory.Exists(ConfigDirectory))
                {
                    Directory.CreateDirectory(ConfigDirectory);
                }
                File.WriteAllText(ConfigFilePath, rawJson, Utf8NoBom);
            }
            catch
            {
            }
        }

        public static void DeleteConfig()
        {
            try
            {
                if (File.Exists(ConfigFilePath))
                {
                    File.Delete(ConfigFilePath);
                }
            }
            catch
            {
            }
        }

        public static bool Save(AppConfig config)
        {
            return SaveTo(ConfigFilePath, config);
        }

        public static bool SaveTo(string filePath, AppConfig config)
        {
            try
            {
                string dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string json;
                using (MemoryStream ms = new MemoryStream())
                {
                    DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(AppConfig));
                    serializer.WriteObject(ms, config);
                    json = Utf8NoBom.GetString(ms.ToArray());
                }

                // Crash-safe atomic write via temp file swap
                string tmpPath = filePath + ".tmp";
                File.WriteAllText(tmpPath, json, Utf8NoBom);
                if (File.Exists(filePath))
                {
                    try
                    {
                        File.Replace(tmpPath, filePath, null, true);
                        return true;
                    }
                    catch
                    {
                        File.Delete(filePath);
                    }
                }
                File.Move(tmpPath, filePath);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void Sanitize(PinWidgetConfig w)
        {
            if (string.IsNullOrEmpty(w.Id)) w.Id = Guid.NewGuid().ToString("N");
            if (w.BaseLongEdge < 80) w.BaseLongEdge = 320;
            if (w.BaseLongEdge > 2400) w.BaseLongEdge = 2400;
            if (w.FixedWidth < 80) w.FixedWidth = 320;
            if (w.FixedWidth > 2400) w.FixedWidth = 2400;
            if (w.FixedHeight < 80) w.FixedHeight = 240;
            if (w.FixedHeight > 2400) w.FixedHeight = 2400;
            if (w.GridCols < 1) w.GridCols = 3;
            if (w.GridRows < 1) w.GridRows = 3;
            if (w.GridIconSpacing < 0) w.GridIconSpacing = 0;
            if (w.GridIconSpacing > 80) w.GridIconSpacing = 80;
            if (w.GridEdgeOffsetX < -300) w.GridEdgeOffsetX = -300;
            if (w.GridEdgeOffsetX > 300) w.GridEdgeOffsetX = 300;
            if (w.GridEdgeOffsetY < -300) w.GridEdgeOffsetY = -300;
            if (w.GridEdgeOffsetY > 300) w.GridEdgeOffsetY = 300;
            if (w.Opacity < 0.15) w.Opacity = 0.15;
            if (w.Opacity > 1.0) w.Opacity = 1.0;
            if (w.CornerRadius < 0) w.CornerRadius = 0;
            if (w.CornerRadius > 80) w.CornerRadius = 80;
            if (w.IntervalSeconds < 0) w.IntervalSeconds = 60;
        }
    }
}
