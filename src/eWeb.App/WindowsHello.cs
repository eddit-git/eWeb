using System.Runtime.InteropServices;
using eWeb.Core;
using Microsoft.Extensions.Logging;

namespace eWeb.App;

/// <summary>
/// Asks for the fingerprint, face or PIN set up in Windows. Calls UserConsentVerifier through COM, because the official
/// projection of the Windows Runtime would add 25 MB to eWeb for this one question.
/// </summary>
internal sealed partial class WindowsHello(ILogger<WindowsHello> logger) : IUserVerifier
{
    private const string ClassName = "Windows.Security.Credentials.UI.UserConsentVerifier";
    private const int Available = 0;
    private const int Verified = 0;
    private static readonly int[] MissingAnswers = [1, 2, 3]; // DeviceNotPresent, NotConfiguredForUser, DisabledByPolicy
    private static readonly Guid ResultOperation = new("fd596ffd-2318-558f-9dbe-d21df43764a5");

    public async Task<UserVerification> VerifyAsync(nint window, string reason)
    {
        try
        {
            GetFactory<IUserConsentVerifierStatics>().CheckAvailabilityAsync(out var availability);
            if (await GetResultAsync(availability) != Available) return UserVerification.Unavailable;

            nint operation;
            Marshal.ThrowExceptionForHR(WindowsCreateString(reason, reason.Length, out var text));
            try { GetFactory<IUserConsentVerifierInterop>().RequestVerificationForWindowAsync(window, text, ResultOperation, out operation); }
            finally { _ = WindowsDeleteString(text); }
            var answer = await GetResultAsync(operation);
            return answer == Verified ? UserVerification.Confirmed : MissingAnswers.Contains(answer) ? UserVerification.Unavailable : UserVerification.Refused;
        }
        // Not every edition of Windows has it.
        catch (Exception ex) when (ex is COMException or InvalidCastException or EntryPointNotFoundException)
        {
            logger.LogWarning("Windows Hello is not available: {Code}", ex.HResult);
            return UserVerification.Unavailable;
        }
    }

    private static T GetFactory<T>() where T : class
    {
        Marshal.ThrowExceptionForHR(WindowsCreateString(ClassName, ClassName.Length, out var name));
        try
        {
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(name, typeof(T).GUID, out var factory));
            try { return (T)Marshal.GetObjectForIUnknown(factory); }
            finally { Marshal.Release(factory); }
        }
        finally { _ = WindowsDeleteString(name); }
    }

    /// <summary>Both operations end in an enumeration, so one interface fits the two.</summary>
    private static async Task<int> GetResultAsync(nint pointer)
    {
        const int started = 0, completed = 1;
        object operation;
        try { operation = Marshal.GetObjectForIUnknown(pointer); }
        finally { Marshal.Release(pointer); }
        var info = (IAsyncInfo)operation;
        int status;
        for (info.GetStatus(out status); status == started; info.GetStatus(out status)) await Task.Delay(50);
        if (status != completed) return -1;
        int result;
        if (operation is IAsyncVerificationOperation verification) verification.GetResults(out result);
        else ((IAsyncAvailabilityOperation)operation).GetResults(out result);
        return result;
    }

    [LibraryImport("combase.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial int WindowsCreateString(string text, int length, out nint result);
    [LibraryImport("combase.dll")] private static partial int WindowsDeleteString(nint text);
    [LibraryImport("combase.dll")] private static partial int RoGetActivationFactory(nint className, in Guid interfaceId, out nint factory);

    // The first three methods of every Windows Runtime interface are unused here.
    [ComImport, Guid("AF4F3F91-564C-4DDC-B8B5-973447627C65"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUserConsentVerifierStatics
    {
        void GetIids(); void GetRuntimeClassName(); void GetTrustLevel();
        void CheckAvailabilityAsync(out nint operation);
    }

    [ComImport, Guid("39E050C3-4E74-441A-8DC0-B81104DF949C"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUserConsentVerifierInterop
    {
        void GetIids(); void GetRuntimeClassName(); void GetTrustLevel();
        void RequestVerificationForWindowAsync(nint window, nint message, in Guid interfaceId, out nint operation);
    }

    [ComImport, Guid("00000036-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAsyncInfo
    {
        void GetIids(); void GetRuntimeClassName(); void GetTrustLevel();
        void GetId(out uint id);
        void GetStatus(out int status);
    }

    [ComImport, Guid("FD596FFD-2318-558F-9DBE-D21DF43764A5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAsyncVerificationOperation
    {
        void GetIids(); void GetRuntimeClassName(); void GetTrustLevel();
        void SetCompleted(nint handler); void GetCompleted(out nint handler);
        void GetResults(out int result);
    }

    [ComImport, Guid("DDD384F3-D818-5D83-AB4B-32119C28587C"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAsyncAvailabilityOperation
    {
        void GetIids(); void GetRuntimeClassName(); void GetTrustLevel();
        void SetCompleted(nint handler); void GetCompleted(out nint handler);
        void GetResults(out int result);
    }
}
