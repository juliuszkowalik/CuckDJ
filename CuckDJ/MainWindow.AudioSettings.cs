using System.Diagnostics;
using System.Runtime.Versioning;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace CuckDJ;

public sealed partial class MainWindow
{
    private AudioOutputSettings audioOutput;

    private async void ShowAudioSettings(object sender, RoutedEventArgs e)
    {
        if (!OperatingSystem.IsWindows()) return;

        var wasapi = new ComboBoxItem { Content = "WASAPI", Tag = AudioDriver.Wasapi };
        var asio = new ComboBoxItem { Content = "ASIO", Tag = AudioDriver.Asio };
        var driverPicker = new ComboBox
        {
            ItemsSource = new[] { wasapi, asio },
            SelectedItem = audioOutput.Driver == AudioDriver.Asio ? asio : wasapi,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var devicePicker = new ComboBox
        {
            PlaceholderText = "Select an output",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 440 };
        AutomationProperties.SetName(driverPicker, "Audio driver");
        AutomationProperties.SetName(devicePicker, "Output device");

        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var apply = new Button { Content = "Apply", IsDefault = true };
        AudioDriver SelectedDriver() => (AudioDriver)((ComboBoxItem)driverPicker.SelectedItem).Tag;
        void LoadDevices()
        {
            var driver = SelectedDriver();
            var devices = ListAudioOutputs(driver, out var error);
            var savedDevice = driver == audioOutput.Driver
                ? devices.Find(device => device.Id == audioOutput.DeviceId)
                : null;
            devicePicker.ItemsSource = devices;
            devicePicker.SelectedItem = savedDevice ?? devices.FirstOrDefault();
            devicePicker.IsEnabled = devices.Count > 0;
            apply.IsEnabled = devicePicker.SelectedItem != null;
            hint.Text = error ?? (driver == AudioDriver.Asio && devices.Count == 0 ? "No ASIO drivers found." : null);
            hint.IsVisible = hint.Text != null;
        }

        LoadDevices();
        driverPicker.SelectionChanged += (_, _) => LoadDevices();
        devicePicker.SelectionChanged += (_, _) => apply.IsEnabled = devicePicker.SelectedItem != null;
        var panel = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = "Driver" }, driverPicker,
                new TextBlock { Text = "Output device" }, devicePicker, hint
            }
        };
        var dialog = CreateDialog("Preview Audio", panel, cancel, apply);
        cancel.Click += (_, _) => dialog.Close(false);
        apply.Click += (_, _) => dialog.Close(true);
        if (!await dialog.ShowDialog<bool>(this) || devicePicker.SelectedItem is not AudioOutputDevice device) return;

        var selection = new AudioOutputSettings { Driver = SelectedDriver(), DeviceId = device.Id };
        if (selection.Driver == audioOutput.Driver && selection.DeviceId == audioOutput.DeviceId) return;
        try
        {
            database.SaveAudioOutputSettings(selection);
            audioOutput = selection;
            StopPreview();
            StatusText.Text = $"Preview audio output set to {device.Name}.";
        }
        catch (Exception exception)
        {
            Trace.WriteLine(exception);
            await ShowMessage("Audio Settings", "Could not save your audio settings.");
        }
    }

    [SupportedOSPlatform("windows")]
    private static List<AudioOutputDevice> ListAudioOutputs(AudioDriver driver, out string error)
    {
        error = null;
        var devices = new List<AudioOutputDevice>();
        try
        {
            if (driver == AudioDriver.Asio)
            {
                devices.AddRange(AsioOut.GetDriverNames().Select(name => new AudioOutputDevice(name, name)));
            }
            else
            {
                devices.Add(new AudioOutputDevice(null, "Windows default"));
                using var enumerator = new MMDeviceEnumerator();
                using var endpoints = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
                foreach (var endpoint in endpoints)
                {
                    using (endpoint) devices.Add(new AudioOutputDevice(endpoint.ID, endpoint.FriendlyName));
                }
            }
        }
        catch (Exception exception)
        {
            Trace.WriteLine(exception);
            error = "Could not list all audio outputs.";
        }
        return devices;
    }

    private sealed record AudioOutputDevice(string Id, string Name)
    {
        public override string ToString() => Name;
    }
}
