using OpenCNCPilot.Communication;
using OpenCNCPilot.Util;
using System;
using System.Collections.Generic;
using System.IO.Ports;
using System.Linq;
using System.Management;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace OpenCNCPilot
{
    /// <summary>
    /// Interaction logic for SettingsWindow.xaml
    /// </summary>
    public partial class SettingsWindow : Window
    {
        private const string LoadingMessage = "Loading ports...";
        private const string NoPortsMessage = "No serial ports found";
        private const string ErrorMessage = "Failed to load ports";

        private bool _isLoadingPorts;
        private bool _initialLoadCompleted;
        private ComboBoxItem _statusItem;
        private string _pendingSerialPortSelection;
        private ComboBoxItem _missingPortItem;
        private ComboBoxItem _loadingSelectionItem;

        public SettingsWindow()
        {
            InitializeComponent();

            Loaded += SettingsWindow_Loaded;
            comboBoxConnectionType.ItemsSource = Enum.GetValues(typeof(ConnectionType)).Cast<ConnectionType>();
        }

        private async void SettingsWindow_Loaded(object sender, RoutedEventArgs e)
        {
            Loaded -= SettingsWindow_Loaded;
            await RefreshSerialPortsAsync(false);
        }

        private async void ComboBoxSerialPort_DropDownOpened(object sender, EventArgs e)
        {
            await RefreshSerialPortsAsync(true);
        }

        private void ClearMissingPortPlaceholder()
        {
            if (_missingPortItem != null)
            {
                string placeholderPort = _missingPortItem.Tag as string ?? "<unknown>";
                ComboBoxSerialPort.Items.Remove(_missingPortItem);
                _missingPortItem = null;
            }
        }

        private void EnsureMissingPortPlaceholder(string portName)
        {
            ClearMissingPortPlaceholder();

            string label = string.Format("{0} (unavailable)", portName);
            _missingPortItem = new ComboBoxItem
            {
                Tag = portName,
                Content = label,
                FontStyle = FontStyles.Italic
            };

            ComboBoxSerialPort.Items.Insert(0, _missingPortItem);
        }

        private async Task RefreshSerialPortsAsync(bool preserveSelection)
        {
            if (_isLoadingPorts)
            {
                return;
            }

            _isLoadingPorts = true;

            bool hasExistingPorts = ComboBoxSerialPort.Items.Cast<object>()
                .Any(item => !ReferenceEquals(item, _statusItem) && !ReferenceEquals(item, _loadingSelectionItem));
            bool keepExistingItems = preserveSelection && _initialLoadCompleted && hasExistingPorts;

            string previouslySelected = preserveSelection
                ? ComboBoxSerialPort.SelectedValue as string
                : Properties.Settings.Default.SerialPortName;


            if (!keepExistingItems)
            {
                ComboBoxSerialPort.IsEnabled = false;
            }

            ShowStatusMessage(LoadingMessage, keepExistingItems);

            try
            {
                List<KeyValuePair<string, string>> ports = await Task.Run(EnumerateSerialPorts);

                RemoveStatusMessage();

                if (ports.Count == 0)
                {
                    ComboBoxSerialPort.Items.Clear();

                    string retainedSelection = _pendingSerialPortSelection ?? previouslySelected;
                    if (!string.IsNullOrWhiteSpace(retainedSelection))
                    {
                        EnsureMissingPortPlaceholder(retainedSelection);
                        ComboBoxSerialPort.SelectedItem = _missingPortItem;
                        ComboBoxSerialPort.SelectedValue = retainedSelection;
                        ComboBoxSerialPort.IsEnabled = true;
                        SetSerialPortSelection(retainedSelection);
                        _pendingSerialPortSelection = retainedSelection;
                    }
                    else
                    {
                        ClearMissingPortPlaceholder();
                        ComboBoxSerialPort.SelectedItem = null;
                        ComboBoxSerialPort.IsEnabled = false;
                        _pendingSerialPortSelection = null;
                        SetSerialPortSelection(null);
                        ShowStatusMessage(NoPortsMessage, false);
                    }

                    _initialLoadCompleted = true;
                    return;
                }

                ComboBoxSerialPort.Items.Clear();
                ClearMissingPortPlaceholder();

                foreach (KeyValuePair<string, string> port in ports)
                {
                    ComboBoxSerialPort.Items.Add(new ComboBoxItem { Content = port.Value, Tag = port.Key });
                }

                ComboBoxSerialPort.IsEnabled = true;
                _initialLoadCompleted = true;

                string effectiveSelection;

                if (!string.IsNullOrWhiteSpace(_pendingSerialPortSelection))
                {
                    effectiveSelection = _pendingSerialPortSelection;
                }
                else
                {
                    effectiveSelection = ResolveSelection(previouslySelected);
                }

                if (!string.IsNullOrWhiteSpace(effectiveSelection))
                {
                    ComboBoxItem matchingItem = ComboBoxSerialPort.Items
                        .OfType<ComboBoxItem>()
                        .FirstOrDefault(item => string.Equals(item.Tag as string, effectiveSelection, StringComparison.OrdinalIgnoreCase));

                    if (matchingItem != null)
                    {
                        ClearMissingPortPlaceholder();
                        ComboBoxSerialPort.SelectedItem = matchingItem;
                        ComboBoxSerialPort.SelectedValue = effectiveSelection;
                        SetSerialPortSelection(effectiveSelection);
                        _pendingSerialPortSelection = null;
                    }
                    else
                    {
                        EnsureMissingPortPlaceholder(effectiveSelection);
                        ComboBoxSerialPort.SelectedItem = _missingPortItem;
                        ComboBoxSerialPort.SelectedValue = effectiveSelection;
                        SetSerialPortSelection(effectiveSelection);
                        _pendingSerialPortSelection = null;
                    }
                }
                else
                {
                    string confirmedPort = Properties.Settings.Default.SerialPortConfirmed
                        ? Properties.Settings.Default.SerialPortName
                        : null;

                    if (!string.IsNullOrWhiteSpace(confirmedPort))
                    {
                        EnsureMissingPortPlaceholder(confirmedPort);
                        ComboBoxSerialPort.SelectedItem = _missingPortItem;
                        ComboBoxSerialPort.SelectedValue = confirmedPort;
                        SetSerialPortSelection(confirmedPort);
                        _pendingSerialPortSelection = confirmedPort;
                    }
                    else
                    {
                        ClearMissingPortPlaceholder();
                        ComboBoxSerialPort.SelectedItem = null;
                        SetSerialPortSelection(null);
                        _pendingSerialPortSelection = null;
                    }
                }
            }
            catch (Exception ex)
            {
                ShowStatusMessage(ErrorMessage, keepExistingItems);
                ComboBoxSerialPort.IsEnabled = keepExistingItems || _initialLoadCompleted;
                SetSerialPortSelection(ComboBoxSerialPort.SelectedValue as string);
                MessageBox.Show("Failed to enumerate serial ports: " + ex.Message);
            }
            finally
            {
                _isLoadingPorts = false;
            }
        }

        private string ResolveSelection(string previouslySelected)
        {
            if (!string.IsNullOrWhiteSpace(previouslySelected))
                return previouslySelected;

            if (Properties.Settings.Default.SerialPortConfirmed &&
                !string.IsNullOrWhiteSpace(Properties.Settings.Default.SerialPortName))
            {
                return Properties.Settings.Default.SerialPortName;
            }

            return null;
        }

        private void ShowStatusMessage(string message, bool keepExistingItems)
        {

            if (_statusItem == null)
            {
                _statusItem = new ComboBoxItem { IsEnabled = false };
            }

            _statusItem.Content = message;

            if (keepExistingItems)
            {
                if (!ComboBoxSerialPort.Items.Contains(_statusItem))
                {
                    ComboBoxSerialPort.Items.Insert(0, _statusItem);
                }
            }
            else
            {
                string currentValue = ComboBoxSerialPort.SelectedValue as string;
                string currentLabel = (ComboBoxSerialPort.SelectedItem as ComboBoxItem)?.Content?.ToString();

                ComboBoxSerialPort.Items.Clear();

                if (!string.IsNullOrWhiteSpace(currentValue))
                {
                    if (_loadingSelectionItem == null)
                    {
                        _loadingSelectionItem = new ComboBoxItem { IsEnabled = false };
                    }

                    _loadingSelectionItem.Tag = currentValue;
                    _loadingSelectionItem.Content = string.IsNullOrWhiteSpace(currentLabel) ? currentValue : currentLabel;

                    ComboBoxSerialPort.Items.Add(_loadingSelectionItem);
                    ComboBoxSerialPort.SelectedItem = _loadingSelectionItem;
                    ComboBoxSerialPort.SelectedValue = currentValue;

                }
                else
                {
                    ClearLoadingSelectionPlaceholder();
                    ComboBoxSerialPort.SelectedItem = null;
                }

                ComboBoxSerialPort.Items.Add(_statusItem);

                if (ComboBoxSerialPort.SelectedItem == null)
                {
                    ComboBoxSerialPort.SelectedItem = _statusItem;
                }
            }
        }

        private void RemoveStatusMessage()
        {
            if (ComboBoxSerialPort.Items.Contains(_statusItem))
            {
                ComboBoxSerialPort.Items.Remove(_statusItem);
            }

            ClearLoadingSelectionPlaceholder();
        }

        private void ClearLoadingSelectionPlaceholder()
        {
            if (_loadingSelectionItem != null)
            {
                if (ComboBoxSerialPort.Items.Contains(_loadingSelectionItem))
                {
                    ComboBoxSerialPort.Items.Remove(_loadingSelectionItem);
                }

                _loadingSelectionItem = null;
            }
        }

        private void ComboBoxSerialPort_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            string selectedPort = ComboBoxSerialPort.SelectedValue as string;

            if (_isLoadingPorts)
            {
                bool userInteracting = ComboBoxSerialPort.IsDropDownOpen || ComboBoxSerialPort.IsKeyboardFocusWithin || ComboBoxSerialPort.IsFocused;

                if (!userInteracting)
                {
                    return;
                }

                if (!string.IsNullOrWhiteSpace(selectedPort))
                {
                    _pendingSerialPortSelection = selectedPort;
                }
                return;
            }

            if (ReferenceEquals(ComboBoxSerialPort.SelectedItem, _statusItem))
            {
                _pendingSerialPortSelection = null;
                SetSerialPortSelection(null);
                return;
            }

            string effectivePort = string.IsNullOrWhiteSpace(selectedPort) ? null : selectedPort;
            _pendingSerialPortSelection = null;
            SetSerialPortSelection(effectivePort);
        }

        private void SetSerialPortSelection(string portName)
        {
            string normalizedPort = portName ?? string.Empty;
            bool isConfirmed = !string.IsNullOrWhiteSpace(portName);

            string currentPort = Properties.Settings.Default.SerialPortName;
            bool currentConfirmed = Properties.Settings.Default.SerialPortConfirmed;


            if (!string.Equals(currentPort, normalizedPort, StringComparison.OrdinalIgnoreCase))
            {
                Properties.Settings.Default.SerialPortName = normalizedPort;
            }

            if (currentConfirmed != isConfirmed)
            {
                Properties.Settings.Default.SerialPortConfirmed = isConfirmed;
            }
        }

        private static List<KeyValuePair<string, string>> EnumerateSerialPorts()
        {
            Dictionary<string, string> ports = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(@"root\CIMV2", "SELECT * FROM Win32_SerialPort"))
                {
                    foreach (ManagementObject queryObj in searcher.Get())
                    {
                        string id = queryObj["DeviceID"] as string;
                        string name = queryObj["Name"] as string;

                        if (!string.IsNullOrEmpty(id) && !ports.ContainsKey(id))
                        {
                            ports.Add(id, string.IsNullOrEmpty(name) ? id : name);
                        }
                    }
                }
            }
            catch (ManagementException)
            {
                // Ignore WMI failures
            }

            foreach (string port in SerialPort.GetPortNames())
            {
                if (!ports.ContainsKey(port))
                {
                    ports.Add(port, port);
                }
            }

            return ports
                .OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private void Window_Closed(object sender, EventArgs e)
        {
            Properties.Settings.Default.Save();
        }

        private void FirmwareType_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            Util.GrblCodeTranslator.Reload();
        }
    }
}

