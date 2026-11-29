using System.Runtime.InteropServices;

namespace Exoplanetes.Services;

/// <summary>
/// Opens native Windows folder and single/multi-file pickers via COM IFileOpenDialog on an STA thread.
/// </summary>
internal static class FolderPicker
{
    private const uint FOS_PICKFOLDERS = 0x00000020;
    private const uint FOS_FORCEFILESYSTEM = 0x00000040;
    private const uint FOS_ALLOWMULTISELECT = 0x00000200;
    private const uint FOS_PATHMUSTEXIST = 0x00000800;
    private const uint FOS_FILEMUSTEXIST = 0x00001000;
    private const uint SIGDN_FILESYSPATH = 0x80058000;

    private static readonly (string Name, string Spec)[] IconAndImageFilters =
    [
        ("Icon & Image Files (*.ico;*.png;*.jpg;*.jpeg;*.exe)", "*.ico;*.png;*.jpg;*.jpeg;*.exe"),
        ("Image Files (*.png;*.jpg;*.jpeg;*.bmp;*.webp)", "*.png;*.jpg;*.jpeg;*.bmp;*.webp"),
        ("Icons & Executables (*.ico;*.exe)", "*.ico;*.exe"),
        ("All Files (*.*)", "*.*"),
    ];

    private static readonly (string Name, string Spec)[] GameFileFilters =
    [
        ("Game Executables & Shortcuts (*.exe;*.lnk;*.url;*.bat;*.cmd)", "*.exe;*.lnk;*.url;*.bat;*.cmd"),
        ("Executables (*.exe)", "*.exe"),
        ("Shortcuts (*.lnk;*.url)", "*.lnk;*.url"),
        ("Batch & Scripts (*.bat;*.cmd)", "*.bat;*.cmd"),
        ("All Files (*.*)", "*.*"),
    ];

    public static string? PickFolder(string title = "Select a local games folder to scan")
    {
        var results = RunFileOpenDialog(title, pickFolders: true, allowMultiSelect: false, filters: null);
        return results.Count > 0 ? results[0] : null;
    }

    public static string? PickIconOrImageFile(string title = "Select a custom icon (.ico, .png, .jpg, .exe)")
    {
        var results = RunFileOpenDialog(title, pickFolders: false, allowMultiSelect: false, filters: IconAndImageFilters);
        return results.Count > 0 ? results[0] : null;
    }

    public static IReadOnlyList<string> PickMultipleGameFiles(
        string title = "Select one or more game executables or shortcuts (Ctrl/Shift-click)") =>
        RunFileOpenDialog(title, pickFolders: false, allowMultiSelect: true, filters: GameFileFilters);

    private static List<string> RunFileOpenDialog(
        string title,
        bool pickFolders,
        bool allowMultiSelect,
        (string Name, string Spec)[]? filters)
    {
        var selected = new List<string>();
        var thread = new Thread(() =>
        {
            try
            {
                var dialogType = Type.GetTypeFromCLSID(new Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7"));
                if (dialogType is null)
                {
                    return;
                }

                var dialog = (IFileOpenDialog)Activator.CreateInstance(dialogType)!;
                var allocatedPtrs = new List<nint>();
                try
                {
                    dialog.GetOptions(out uint options);
                    var updatedOptions = pickFolders
                        ? options | FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM
                        : (options & ~FOS_PICKFOLDERS) | FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST | FOS_FILEMUSTEXIST;

                    if (allowMultiSelect)
                    {
                        updatedOptions |= FOS_ALLOWMULTISELECT;
                    }
                    else
                    {
                        updatedOptions &= ~FOS_ALLOWMULTISELECT;
                    }

                    dialog.SetOptions(updatedOptions);
                    dialog.SetTitle(title);

                    if (!pickFolders && filters is { Length: > 0 })
                    {
                        var structSize = Marshal.SizeOf<ComDlgFilterSpec>();
                        var arrayPtr = Marshal.AllocHGlobal(structSize * filters.Length);
                        allocatedPtrs.Add(arrayPtr);

                        for (int i = 0; i < filters.Length; i++)
                        {
                            var namePtr = Marshal.StringToHGlobalUni(filters[i].Name);
                            var specPtr = Marshal.StringToHGlobalUni(filters[i].Spec);
                            allocatedPtrs.Add(namePtr);
                            allocatedPtrs.Add(specPtr);

                            var spec = new ComDlgFilterSpec { Name = namePtr, Spec = specPtr };
                            Marshal.StructureToPtr(spec, nint.Add(arrayPtr, i * structSize), fDeleteOld: false);
                        }

                        dialog.SetFileTypes((uint)filters.Length, arrayPtr);
                        dialog.SetFileTypeIndex(1);
                    }

                    int hr = dialog.Show(nint.Zero);
                    if (hr == 0)
                    {
                        if (allowMultiSelect)
                        {
                            dialog.GetResults(out var resultsArray);
                            if (resultsArray is not null)
                            {
                                try
                                {
                                    resultsArray.GetCount(out uint count);
                                    for (uint i = 0; i < count; i++)
                                    {
                                        resultsArray.GetItemAt(i, out var item);
                                        if (item is null)
                                        {
                                            continue;
                                        }

                                        try
                                        {
                                            item.GetDisplayName(SIGDN_FILESYSPATH, out var path);
                                            if (!string.IsNullOrWhiteSpace(path))
                                            {
                                                selected.Add(path);
                                            }
                                        }
                                        finally
                                        {
                                            Marshal.ReleaseComObject(item);
                                        }
                                    }
                                }
                                finally
                                {
                                    Marshal.ReleaseComObject(resultsArray);
                                }
                            }
                        }
                        else
                        {
                            dialog.GetResult(out var item);
                            if (item is not null)
                            {
                                try
                                {
                                    item.GetDisplayName(SIGDN_FILESYSPATH, out var path);
                                    if (!string.IsNullOrWhiteSpace(path))
                                    {
                                        selected.Add(path);
                                    }
                                }
                                finally
                                {
                                    Marshal.ReleaseComObject(item);
                                }
                            }
                        }
                    }
                }
                finally
                {
                    foreach (var ptr in allocatedPtrs)
                    {
                        Marshal.FreeHGlobal(ptr);
                    }

                    Marshal.ReleaseComObject(dialog);
                }
            }
            catch
            {
                selected.Clear();
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return selected;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ComDlgFilterSpec
    {
        public nint Name;
        public nint Spec;
    }

    [ComImport]
    [Guid("D57C7288-D4AD-4768-BE02-9D969532D960")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOpenDialog
    {
        [PreserveSig] int Show(nint hwndOwner);
        void SetFileTypes(uint cFileTypes, nint rgFilterSpec);
        void SetFileTypeIndex(uint iFileType);
        void GetFileTypeIndex(out uint piFileType);
        void Advise(nint pfde, out uint pdwCookie);
        void Unadvise(uint dwCookie);
        void SetOptions(uint fos);
        void GetOptions(out uint pfos);
        void SetDefaultFolder(IShellItem psi);
        void SetFolder(IShellItem psi);
        void GetFolder(out IShellItem ppsi);
        void GetCurrentSelection(out IShellItem ppsi);
        void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);
        void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
        void GetResult(out IShellItem ppsi);
        void AddPlace(IShellItem psi, int fdap);
        void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
        void Close(int hr);
        void SetClientGuid(ref Guid guid);
        void ClearClientData();
        void SetFilter(nint pFilter);
        void GetResults(out IShellItemArray ppenum);
        void GetSelectedItems(out IShellItemArray ppsai);
    }

    [ComImport]
    [Guid("B63EA76D-1F85-456F-A19C-48159EFA858B")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemArray
    {
        void BindToHandler(nint pbc, ref Guid bhid, ref Guid riid, out nint ppvOut);
        void GetPropertyStore(int flags, ref Guid riid, out nint ppv);
        void GetPropertyDescriptionList(nint keyType, ref Guid riid, out nint ppv);
        void GetAttributes(int dwAttribFlags, uint sfgaoMask, out uint psfgaoAttribs);
        void GetCount(out uint pdwNumItems);
        void GetItemAt(uint dwIndex, out IShellItem ppsi);
        void EnumItems(out nint ppenumShellItems);
    }

    [ComImport]
    [Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(nint pbc, ref Guid bhid, ref Guid riid, out nint ppv);
        void GetParent(out IShellItem ppsi);
        void GetDisplayName(uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
        void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        void Compare(IShellItem psi, uint hint, out int piOrder);
    }
}
