using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using ImageStash.Seams;

namespace ImageStash.Windows.Seams;

public sealed partial class WindowsDialogsAndExplorer
{
    internal const uint FosOverwritePrompt = 0x2;
    private const uint FosForceFileSystem = 0x40;
    private const uint FosPathMustExist = 0x800;
    private const uint FosNoReadOnlyReturn = 0x8000;
    internal static uint SaveDialogFlags => FosOverwritePrompt | FosForceFileSystem | FosPathMustExist | FosNoReadOnlyReturn;
    private const uint SigdnFileSysPath = 0x80058000;
    private const uint FdeorDefault = 0;

    /// <summary>
    /// Native <c>IFileSaveDialog</c> with <c>IFileDialogEvents::OnOverwrite</c> (Windows SDK 10.0.22621.0
    /// <c>ShObjIdl_core.h</c>), so Save a copy… learns overwrite confirmation directly from the dialog rather than
    /// inferring it from post-picker <c>File.Exists</c> (G9, S16).
    /// </summary>
    public Task<SavedFileChoice?> SaveFileWithConfirmation(TopLevel owner, string title, string suggestedFileName, PickerFilter fileType)
    {
        var parent = owner.TryGetPlatformHandle()?.Handle ?? 0;
        var done = new TaskCompletionSource<SavedFileChoice?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                done.SetResult(ShowSaveDialogOnSta(parent, title, suggestedFileName, fileType));
            }
            catch (Exception e)
            {
                done.SetException(e);
            }
        })
        {
            IsBackground = true,
            Name = "Save file dialog",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    private static SavedFileChoice? ShowSaveDialogOnSta(nint parent, string title, string suggestedFileName, PickerFilter fileType)
    {
        IFileSaveDialog? dialog = null;
        IShellItem? result = null;
        uint cookie = 0;
        var advised = false;
        try
        {
            dialog = (IFileSaveDialog)new FileSaveDialogClass();
            var events = new SaveDialogEvents();
            CheckHr(dialog.Advise(events, out cookie));
            advised = true;

            CheckHr(dialog.GetOptions(out var options));
            CheckHr(dialog.SetOptions(options | SaveDialogFlags));
            CheckHr(dialog.SetTitle(title));
            CheckHr(dialog.SetFileName(suggestedFileName));

            var defaultExtension = Path.GetExtension(suggestedFileName).TrimStart('.');
            if (defaultExtension.Length > 0)
            {
                CheckHr(dialog.SetDefaultExtension(defaultExtension));
            }

            var spec = new ComDlgFilterSpec { Name = fileType.Name, Spec = string.Join(";", fileType.Patterns) };
            CheckHr(dialog.SetFileTypes(1, [spec]));
            CheckHr(dialog.SetFileTypeIndex(1));

            var activeParent = parent != 0 && IsWindow(parent) ? parent : 0;
            var shown = dialog.Show(activeParent);
            if (shown == Cancelled)
            {
                return null;
            }

            CheckHr(shown);
            CheckHr(dialog.GetResult(out result));
            var rawPath = ReadFileSysPathOrThrow(result);
            return new SavedFileChoice(FinalPath(rawPath), events.WasOverwritten(rawPath));
        }
        finally
        {
            if (result is not null && Marshal.IsComObject(result))
            {
                Marshal.FinalReleaseComObject(result);
            }

            if (dialog is not null)
            {
                if (advised)
                {
                    dialog.Unadvise(cookie);
                }

                if (Marshal.IsComObject(dialog))
                {
                    Marshal.FinalReleaseComObject(dialog);
                }
            }
        }
    }

    private static string ReadFileSysPathOrThrow(IShellItem item)
    {
        var hr = item.GetDisplayName(SigdnFileSysPath, out var ptr);
        CheckHr(hr);
        if (ptr == IntPtr.Zero)
        {
            throw new InvalidOperationException("Windows returned no file path for the chosen file.");
        }

        try
        {
            var path = Marshal.PtrToStringUni(ptr);
            return string.IsNullOrEmpty(path) ? throw new InvalidOperationException("Windows returned an empty file path for the chosen file.") : path;
        }
        finally
        {
            CoTaskMemFree(ptr);
        }
    }

    private static string? ReadFileSysPath(IShellItem item)
    {
        if (item.GetDisplayName(SigdnFileSysPath, out var ptr) < 0 || ptr == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            return Marshal.PtrToStringUni(ptr);
        }
        finally
        {
            CoTaskMemFree(ptr);
        }
    }

    private static void CheckHr(int hr)
    {
        if (hr < 0)
        {
            ExceptionDispatchInfo.Throw(Marshal.GetExceptionForHR(hr)!);
        }
    }

    /// <summary>Records the path Windows asked to overwrite during <c>IFileSaveDialog::Show</c>, returning <c>FDEOR_DEFAULT</c> so the shell shows its standard confirmation prompt.</summary>
    internal sealed class SaveDialogEvents(Func<string, bool>? fileExists = null) : IFileDialogEvents
    {
        private readonly Func<string, bool> fileExists = fileExists ?? File.Exists;
        private string? pendingOverwritePath;
        private string? confirmedOverwritePath;

        public bool WasOverwritten(string chosenRawPath) =>
            confirmedOverwritePath is not null && string.Equals(confirmedOverwritePath, chosenRawPath, StringComparison.OrdinalIgnoreCase);

        public int OnFileOk(IntPtr dialog)
        {
            // Only carry overwrite confirmation across OnFileOk while the prompted file still exists; if the user
            // declined an earlier prompt, the file vanished, and a second submit skipped OnOverwrite, clear it.
            confirmedOverwritePath = pendingOverwritePath is not null && fileExists(pendingOverwritePath) ? pendingOverwritePath : null;
            pendingOverwritePath = null;
            return 0;
        }

        public int OnFolderChanging(IntPtr dialog, IntPtr folder) => 0;

        public int OnFolderChange(IntPtr dialog)
        {
            pendingOverwritePath = null;
            return 0;
        }

        public int OnSelectionChange(IntPtr dialog)
        {
            pendingOverwritePath = null;
            return 0;
        }

        public int OnShareViolation(IntPtr dialog, IntPtr item, out uint response)
        {
            response = 0;
            return 0;
        }

        public int OnTypeChange(IntPtr dialog)
        {
            pendingOverwritePath = null;
            return 0;
        }

        public int OnOverwrite(IntPtr dialog, IShellItem? item, out uint response)
        {
            response = FdeorDefault;
            try
            {
                pendingOverwritePath = item is null ? null : ReadFileSysPath(item);
            }
            finally
            {
                if (item is not null && Marshal.IsComObject(item))
                {
                    Marshal.ReleaseComObject(item);
                }
            }

            return 0;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ComDlgFilterSpec
    {
        [MarshalAs(UnmanagedType.LPWStr)]
        public string Name;

        [MarshalAs(UnmanagedType.LPWStr)]
        public string Spec;
    }

    [ComImport]
    [Guid("C0B4E2F3-BA21-4773-8DBA-335EC946EB8B")]
    private class FileSaveDialogClass
    {
    }

    [ComImport]
    [Guid("84bccd23-5fde-4cdb-aea4-af64b83d78ab")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileSaveDialog
    {
        // IModalWindow
        [PreserveSig] int Show(nint hwndOwner);

        // IFileDialog
        [PreserveSig] int SetFileTypes(uint cFileTypes, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] ComDlgFilterSpec[] rgFilterSpec);
        [PreserveSig] int SetFileTypeIndex(uint iFileType);
        [PreserveSig] int GetFileTypeIndex(out uint piFileType);
        [PreserveSig] int Advise(IFileDialogEvents pfde, out uint pdwCookie);
        [PreserveSig] int Unadvise(uint dwCookie);
        [PreserveSig] int SetOptions(uint fos);
        [PreserveSig] int GetOptions(out uint pfos);
        [PreserveSig] int SetDefaultFolder(IShellItem psi);
        [PreserveSig] int SetFolder(IShellItem psi);
        [PreserveSig] int GetFolder(out IShellItem ppsi);
        [PreserveSig] int GetCurrentSelection(out IShellItem ppsi);
        [PreserveSig] int SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        [PreserveSig] int GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
        [PreserveSig] int SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
        [PreserveSig] int SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);
        [PreserveSig] int SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
        [PreserveSig] int GetResult(out IShellItem ppsi);
        [PreserveSig] int AddPlace(IShellItem psi, uint fdap);
        [PreserveSig] int SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
        [PreserveSig] int Close(int hr);
        [PreserveSig] int SetClientGuid(in Guid guid);
        [PreserveSig] int ClearClientData();
        [PreserveSig] int SetFilter(IntPtr pFilter);

        // IFileSaveDialog
        [PreserveSig] int SetSaveAsItem(IShellItem psi);
        [PreserveSig] int SetProperties(IntPtr pStore);
        [PreserveSig] int SetCollectedProperties(IntPtr pList, [MarshalAs(UnmanagedType.Bool)] bool fAppendDefault);
        [PreserveSig] int GetProperties(out IntPtr ppStore);
        [PreserveSig] int ApplyProperties(IShellItem psi, IntPtr pStore, nint hwnd, IntPtr pSink);
    }

    [ComImport]
    [Guid("973510db-7d7f-452b-8975-74a85828d354")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IFileDialogEvents
    {
        [PreserveSig] int OnFileOk(IntPtr pfd);
        [PreserveSig] int OnFolderChanging(IntPtr pfd, IntPtr psiFolder);
        [PreserveSig] int OnFolderChange(IntPtr pfd);
        [PreserveSig] int OnSelectionChange(IntPtr pfd);
        [PreserveSig] int OnShareViolation(IntPtr pfd, IntPtr psi, out uint pResponse);
        [PreserveSig] int OnTypeChange(IntPtr pfd);
        [PreserveSig] int OnOverwrite(IntPtr pfd, IShellItem? psi, out uint pResponse);
    }

    [ComImport]
    [Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellItem
    {
        [PreserveSig] int BindToHandler(IntPtr bindContext, in Guid handler, in Guid riid, out IntPtr result);
        [PreserveSig] int GetParent(out IShellItem parent);
        [PreserveSig] int GetDisplayName(uint sigdn, out IntPtr name);
        [PreserveSig] int GetAttributes(uint mask, out uint attributes);
        [PreserveSig] int Compare(IShellItem other, uint hint, out int order);
    }
}
