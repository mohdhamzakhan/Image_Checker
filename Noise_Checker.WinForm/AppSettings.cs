using System.Text.Json;

namespace Noise_Checker.WinForm;

/// <summary>Saved next to the exe as noise_settings.json</summary>
public sealed class AppSettings
{
    public string ModelPath { get; set; } = "";
    public string DatasetRoot { get; set; } = "";
    public string DeviceName { get; set; } = "";

    // live check
    public int ModeIndex { get; set; } = 1;              // 0 continuous, 1 triggered, 2 manual
    public double CycleSeconds { get; set; } = 2.0;
    public double TriggerDb { get; set; } = -35;
    public double SilenceDb { get; set; } = -60;
    public double CooldownSeconds { get; set; } = 1.0;
    public double NgThresholdOverride { get; set; } = 0;  // 0 = use the model's own threshold
    public bool ReviewEnabled { get; set; } = false;      // Review band is OFF unless switched on
    public int SaveOkEvery { get; set; } = 0;             // 0 = never save OK clips
    public bool Beep { get; set; } = true;

    // training
    public int SampleRate { get; set; } = 22050;
    public double WindowSeconds { get; set; } = 1.0;
    public double HopSeconds { get; set; } = 0.5;
    public double MinRecall { get; set; } = 0.95;

    private static string FilePath => Path.Combine(AppContext.BaseDirectory, "noise_settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch { /* a broken settings file just means defaults */ }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            File.WriteAllText(FilePath,
                JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}
