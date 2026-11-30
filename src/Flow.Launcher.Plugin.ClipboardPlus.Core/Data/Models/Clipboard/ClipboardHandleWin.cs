// Copyright (c) 2025 Jack251970
// Licensed under the Apache License. See the LICENSE.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Flow.Launcher.Plugin.ClipboardPlus.Core.Data.Models;

/// <summary>
/// ClipboardHandleWin is a class that handles the clipboard
/// https://learn.microsoft.com/en-us/uwp/api/clipboard
/// </summary>
[SupportedOSPlatform("windows10.0.10240.0")]
internal class ClipboardHandleWin : BaseClipboardHandle, IDisposable
{
    #region Fields

    private static string ClassName => nameof(ClipboardHandleWin);

    private PluginInitContext? _context;

    #endregion

    #region Properties

    /// <summary>Whether monitoring is active; stopping must invalidate pending reads.</summary>
    [Browsable(false)]
    internal bool Ready { get; set; }

    // instant in monitor
    internal ClipboardMonitorWin ClipboardMonitorInstance { get; set; } = null!;

    #endregion

    #region Methods

    #region Initialization

    public void SetContext(PluginInitContext context)
    {
        _context = context;
    }

    #endregion

    #region Clipboard Management

    /// <summary>
    /// Starts monitoring the system clipboard.
    /// </summary>
    public void StartMonitoring()
    {
        Ready = true;
        Clipboard.ContentChanged += OnClipboardChanged;
    }

    /// <summary>
    /// Stops monitoring the system clipboard.
    /// </summary>
    public void StopMonitoring()
    {
        Ready = false;
        Clipboard.ContentChanged -= OnClipboardChanged;
        _context.LogDebug(ClassName, "Clipboard content changed listener removed.");
    }

    /// <summary>
    /// Handles the clipboard data change event.
    /// </summary>
    private async void OnClipboardChanged(object? sender, object _)
    {
        try
        {
            // If clipboard-monitoring is enabled, proceed to listening.
            if (_disposed || !Ready || ClipboardMonitorInstance == null || !ClipboardMonitorInstance.MonitorClipboard)
            {
                return;
            }

            var sequence = NativeClipboard.GetClipboardSequenceNumber();
            // Snapshot source before waiting; don't attribute a newer clipboard event to it.
            if (GetApplicationInfo() && ClipboardMonitorInstance.IsPathExcluded(_executablePath))
                return;
            var source = new SourceApplication(_executableHandle, _executableName, _executableTitle, _executablePath);

            var hasNativeImage = ClipboardMonitorInstance.ObservableFormats.Images && NativeClipboard.HasImage();
            var dataObj = hasNativeImage ? null : await NativeClipboard.ReadWithRetryAsync(
                () => Task.FromResult<DataPackageView?>(Clipboard.GetContent()),
                NativeClipboard.GetClipboardSequenceNumber, sequence);

            if (ClipboardMonitorInstance.ObservableFormats.Images &&
                (hasNativeImage || (dataObj != null && IsDataImage(dataObj))))
            {
                var capturedImage = await NativeClipboard.ReadWithRetryAsync<System.Windows.Media.Imaging.BitmapSource>(async () =>
                {
                    var nativeImage = await Task.Run(() => NativeClipboard.GetClipboardSequenceNumber() != sequence ? null : NativeClipboard.ReadNativeImage(
                        code => _context.LogWarn(ClassName, $"Native image decode failed (HRESULT 0x{code:X8}); trying next format.")));
                    if (nativeImage != null) return nativeImage;
                    if (_disposed || !Ready || !ClipboardMonitorInstance.MonitorClipboard ||
                        NativeClipboard.GetClipboardSequenceNumber() != sequence) return null;
                    // Refresh the view on every attempt, rather than reusing a stale WinRT view.
                    try
                    {
                        var view = Clipboard.GetContent();
                        if (view != null && IsDataImage(view))
                        {
                            var image = await GetImageContentAsync(view, code => _context.LogWarn(ClassName, $"WinRT image read failed (HRESULT 0x{code:X8})."));
                            if (image != null) return image;
                        }
                    }
                    catch (COMException ex) when (ex.HResult == DV_E_FORMATETC || ex.HResult == DV_E_TYMED ||
                        ex.HResult == DV_E_CLIPFORMAT || ex.HResult == CLIPBOARD_E_BAD_DATA)
                    {
                        _context.LogWarn(ClassName, $"WinRT image format unavailable (HRESULT 0x{ex.HResult:X8}); trying WPF fallback.");
                    }
                    // WPF can expose a bitmap for native DIB/DIBV5 clipboard formats.
                    return await Win32Helper.StartSTATaskAsync(() =>
                    {
                        var image = System.Windows.Clipboard.GetImage();
                        if (image?.CanFreeze == true) image.Freeze();
                        return image?.IsFrozen == true ? image : null;
                    });
                }, NativeClipboard.GetClipboardSequenceNumber, sequence);

                if (capturedImage != null && !_disposed && Ready && ClipboardMonitorInstance.MonitorClipboard && NativeClipboard.GetClipboardSequenceNumber() == sequence)
                {
                    ClipboardMonitorInstance.ClipboardImage = capturedImage;
                    ClipboardMonitorInstance.Invoke(capturedImage, DataType.Image, source);
                    return;
                }
                if (_disposed || !Ready || !ClipboardMonitorInstance.MonitorClipboard ||
                    NativeClipboard.GetClipboardSequenceNumber() != sequence) return;
                _context.LogWarn(ClassName, "Image capture failed after bounded retries.");
                // A failed native image representation must not discard usable text/files
                // carried by the same clipboard item.
                dataObj = await NativeClipboard.ReadWithRetryAsync(
                    () => Task.FromResult<DataPackageView?>(Clipboard.GetContent()),
                    NativeClipboard.GetClipboardSequenceNumber, sequence);
            }

            if (_disposed || !Ready || !ClipboardMonitorInstance.MonitorClipboard || NativeClipboard.GetClipboardSequenceNumber() != sequence)
                return;
            if (dataObj is null)
            {
                _context.LogWarn(ClassName, "Clipboard content unavailable after bounded retries.");
                return;
            }
            // Determines whether plain text or rich text has been cut/copied.
            if (ClipboardMonitorInstance.ObservableFormats.Texts && IsDataText(dataObj))
            {
                var capturedText = await NativeClipboard.ReadWithRetryAsync<Tuple<string, string, DataType>>(async () =>
                {
                    var view = Clipboard.GetContent();
                    if (view == null || !IsDataText(view)) return null;
                    var (plain, rich, type) = await GetTextContentAsync(view);
                    return Tuple.Create(plain, rich, type);
                }, NativeClipboard.GetClipboardSequenceNumber, sequence);
                if (capturedText == null || _disposed || !Ready || !ClipboardMonitorInstance.MonitorClipboard ||
                    NativeClipboard.GetClipboardSequenceNumber() != sequence) return;
                var (plainText, richText, dataType) = capturedText;
                ClipboardMonitorInstance.ClipboardText = plainText;
                ClipboardMonitorInstance.ClipboardRtfText = richText;

                if (!_disposed && Ready && ClipboardMonitorInstance.MonitorClipboard && NativeClipboard.GetClipboardSequenceNumber() == sequence)
                {
                    ClipboardMonitorInstance.Invoke(
                        dataType == DataType.PlainText ? plainText : richText,
                        dataType,
                        source
                    );
                }
            }
            // Determines whether a file has been cut/copied.
            else if (ClipboardMonitorInstance.ObservableFormats.Files && IsDataFiles(dataObj))
            {
                // If the 'capturedFiles' string array persists as null, then this means
                // that the copied content is of a complex object type since the file-drop
                // format is able to capture more-than-just-file content in the clipboard.
                // Therefore assign the content its rightful type.
                var files = await NativeClipboard.ReadWithRetryAsync<string[]>(async () =>
                {
                    var view = Clipboard.GetContent();
                    return view != null && IsDataFiles(view) ? await GetFilesContentAsync(view) : null;
                }, NativeClipboard.GetClipboardSequenceNumber, sequence);
                if (_disposed || !Ready || !ClipboardMonitorInstance.MonitorClipboard ||
                    NativeClipboard.GetClipboardSequenceNumber() != sequence) return;
                if (files is { Length: > 0 } capturedFiles)
                {
                    if (_disposed || !Ready || !ClipboardMonitorInstance.MonitorClipboard || NativeClipboard.GetClipboardSequenceNumber() != sequence) return;
                    // Clear all existing files before update.
                    ClipboardMonitorInstance.ClipboardFiles.Clear();
                    ClipboardMonitorInstance.ClipboardFiles.AddRange(capturedFiles);
                    ClipboardMonitorInstance.ClipboardFile = capturedFiles[0];

                    if (!_disposed && Ready && ClipboardMonitorInstance.MonitorClipboard && NativeClipboard.GetClipboardSequenceNumber() == sequence)
                    {
                        ClipboardMonitorInstance.Invoke(
                            capturedFiles,
                            DataType.Files,
                            source
                        );
                    }
                }
                else
                {
                    var text = IsDataPlainText(dataObj) ? await GetTextAsync(dataObj) : string.Empty;
                    if (_disposed || !Ready || !ClipboardMonitorInstance.MonitorClipboard || NativeClipboard.GetClipboardSequenceNumber() != sequence) return;
                    ClipboardMonitorInstance.ClipboardObject = dataObj;
                    ClipboardMonitorInstance.ClipboardText = text;

                    if (!_disposed && Ready && ClipboardMonitorInstance.MonitorClipboard && NativeClipboard.GetClipboardSequenceNumber() == sequence)
                    {
                        ClipboardMonitorInstance.Invoke(
                            dataObj,
                            DataType.Other,
                            source
                        );
                    }
                }
            }
            // Determines whether an unknown object has been cut/copied.
            else if (ClipboardMonitorInstance.ObservableFormats.Others && (!IsDataFiles(dataObj)))
            {
                if (!_disposed && Ready && ClipboardMonitorInstance.MonitorClipboard && NativeClipboard.GetClipboardSequenceNumber() == sequence)
                {
                    ClipboardMonitorInstance.Invoke(
                        dataObj,
                        DataType.Other,
                        source
                    );
                }
            }
        }
        catch (AccessViolationException)
        {
            // Use-cases such as Remote Desktop usage might throw this exception.
            // Applications with Administrative privileges can however override
            // this exception when run in a production environment.
        }
        catch (COMException e) when (e.HResult == CLIPBOARD_E_CANT_OPEN)
        {
            _context.LogWarn(ClassName, $"Clipboard read contention (HRESULT 0x{e.HResult:X8}).");
        }
        catch (COMException e) when (e.HResult == CLIPBOARD_E_BAD_DATA)
        {
            // Sometimes data on clipboard is invalid.
            // System.Runtime.InteropServices.COMException (0x800401D3)
            // Bad data in clipboard (0x800401D3 (CLIPBRD_E_BAD_DATA))
        }
        catch (COMException e) when (e.HResult == RPC_SERVER_UNAVAILABLE)
        {
            // Sometimes the clipboard is locked and cannot be accessed.
            // System.Runtime.InteropServices.COMException (0x800706BA)
            // RPC server is unavailable (0x800706BA (RPC_E_SERVER_UNAVAILABLE))
        }
        catch (COMException e) when (e.HResult == DV_E_FORMATETC || e.HResult == DV_E_TYMED || e.HResult == DV_E_CLIPFORMAT)
        {
            // Handle clipboard format-related errors that can occur with remote desktop or virtual items.
            // System.Runtime.InteropServices.COMException (0x80040064): Invalid FORMATETC structure (DV_E_FORMATETC) - The "FileGroupDescriptorW" format contains a virtual folder item that cannot be represented as a StorageItem object.
            // System.Runtime.InteropServices.COMException (0x80040069): Invalid tymed (DV_E_TYMED) - DataPackage does not support the type of storage medium provided by the source app.
            // System.Runtime.InteropServices.COMException (0x8004006A): Invalid clipboard format (DV_E_CLIPFORMAT) - The clipboard format is not supported.
        }
        catch (Exception e)
        {
            _context.LogWarn(ClassName, $"Clipboard capture failed (HRESULT 0x{e.HResult:X8}).");
        }
    }

    #region Helper Methods

    public static bool IsDataImage(DataPackageView dataObj)
    {
        return dataObj.Contains(StandardDataFormats.Bitmap);
    }

    public static bool IsDataText(DataPackageView dataObj)
    {
        return IsDataPlainText(dataObj) || IsDataRichText(dataObj);
    }

    private static bool IsDataPlainText(DataPackageView dataObj)
    {
        return dataObj.Contains(StandardDataFormats.Text) ||
            dataObj.Contains("AnsiText") ||
            dataObj.Contains("OEMText") ||
            dataObj.Contains("TEXT");
    }

    private static bool IsDataRichText(DataPackageView dataObj)
    {
        return dataObj.Contains(StandardDataFormats.Rtf);
    }

    public static bool IsDataFiles(DataPackageView dataObj)
    {
        return dataObj.Contains(StandardDataFormats.StorageItems);
    }

    public static async Task<BitmapImage?> GetImageContentAsync(DataPackageView dataObj, Action<int>? onError = null)
    {
        try
        {
            if (await dataObj.GetBitmapAsync() is RandomAccessStreamReference imageReceived)
            {
                // Open the stream reference
                using var imageStream = await imageReceived.OpenReadAsync();

                // Convert to .NET stream and copy to MemoryStream
                using var netStream = imageStream.AsStreamForRead();
                using var memoryStream = new MemoryStream();
                await netStream.CopyToAsync(memoryStream);
                memoryStream.Position = 0; // Reset position for reading

                try
                {
                    // Create and configure BitmapImage
                    var capturedImage = new BitmapImage();
                    capturedImage.BeginInit();
                    capturedImage.CacheOption = BitmapCacheOption.OnLoad; // Critical for immediate load
                    capturedImage.StreamSource = memoryStream;
                    capturedImage.EndInit();

                    // Enable cross-thread access
                    if (capturedImage.CanFreeze)
                    {
                        capturedImage.Freeze();
                    }

                    return capturedImage.IsFrozen ? capturedImage : null;
                }
                catch (NotSupportedException ex) when (ex.InnerException is COMException comEx && (uint)comEx.HResult == 0x88982F50)
                {
                    onError?.Invoke(comEx.HResult);
                }
            }
        }
        catch (Exception e)
        {
            onError?.Invoke(e.HResult);
        }

        return null;
    }

    public static async Task<(string, string, DataType)> GetTextContentAsync(DataPackageView dataObj)
    {
        var plainText = string.Empty;
        if (IsDataPlainText(dataObj))
        {
            plainText = await GetTextAsync(dataObj) ?? string.Empty;
        }

        var richText = string.Empty;
        if (IsDataRichText(dataObj))
        {
            richText = await dataObj.GetRtfAsync() ?? string.Empty;
        }

        return (plainText, richText, string.IsNullOrEmpty(richText) ? DataType.PlainText : DataType.RichText);
    }

    /// <summary>
    /// Inspired from: https://github.com/WindowSill-app/WindowSill.ClipboardHistory
    /// </summary>
    private static async Task<string> GetTextAsync(DataPackageView dataObj)
    {
        string? text = null;
        if (dataObj.Contains(StandardDataFormats.Text))
        {
            text = await dataObj.GetTextAsync();
        }
        else if (dataObj.Contains("AnsiText"))
        {
            text = await dataObj.GetDataAsync("AnsiText") as string;
        }
        else if (dataObj.Contains("OEMText"))
        {
            text = await dataObj.GetDataAsync("OEMText") as string;
        }
        else if (dataObj.Contains("TEXT"))
        {
            text = await dataObj.GetDataAsync("TEXT") as string;
        }
        return text ?? string.Empty;
    }

    public static async Task<string[]?> GetFilesContentAsync(DataPackageView dataObj)
    {
        // Edited from: FilesystemHelper.cs in https://github.com/files-community/Files
        if (await dataObj.GetStorageItemsAsync() is IReadOnlyList<IStorageItem> source)
        {
            var itemsList = new List<string>();
            foreach (var item in source)
            {
                try
                {
                    if (!string.IsNullOrEmpty(item.Path))
                        itemsList.Add(item.Path);
                }
                catch (Exception ex) when (ex.HResult == DV_E_FORMATETC || ex.HResult == DV_E_TYMED || ex.HResult == DV_E_CLIPFORMAT)
                {
                    // Not support for files from remote desktop
                }
                catch (Exception)
                {
                    // ignored
                }
            }

            return [.. itemsList];
        }

        return null;
    }

    #endregion

    #endregion

    #endregion

    #region IDisposable

    private bool _disposed;

    /// <summary>
    /// Disposes of the clipboard-monitoring resources.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    // <summary>
    /// Disposes all the resources associated with this component.
    /// </summary>
    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            _disposed = true;
            StopMonitoring();
        }
    }

    #endregion
}
