// Unity Gaming Services, as far as Bards' SessionController uses them. There is no Unity backend: sign-in
// succeeds locally, and a "session" is a direct LAN / IP game hosted over Kettle's LiteNetLib transport whose
// join code packs the host's address (Kettle.Net.RoomCode). So Create Room / Join Room keep working unchanged;
// anything that fails surfaces as a SessionException, which SessionController shows on the menu.
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Unity.Services.Core
{
    public enum ServicesInitializationState { Uninitialized, Initializing, Initialized }

    public class InitializationOptions
    {
        internal readonly Dictionary<string, object> Values = new Dictionary<string, object>();
        public InitializationOptions SetOption(string key, object value) { Values[key] = value; return this; }
        public bool TryGetOption<T>(string key, out T option)
        {
            if (Values.TryGetValue(key, out var v) && v is T t) { option = t; return true; }
            option = default; return false;
        }
    }

    public static class UnityServices
    {
        public static ServicesInitializationState State { get; private set; } = ServicesInitializationState.Uninitialized;
        public static event Action Initialized;
        public static event Action<Exception> InitializeFailed;
        public static Task InitializeAsync() => InitializeAsync(new InitializationOptions());
        public static Task InitializeAsync(InitializationOptions options)
        {
            if (State != ServicesInitializationState.Initialized)
            {
                State = ServicesInitializationState.Initialized;
                Kettle.Log.Info("[Services] Unity Services stand-in initialized (direct LAN/IP sessions, no Unity backend).");
                Initialized?.Invoke();
            }
            return Task.CompletedTask;
        }
    }

    public class RequestFailedException : Exception
    {
        public int ErrorCode { get; }
        public RequestFailedException(int errorCode, string message) : base(message) { ErrorCode = errorCode; }
        public RequestFailedException(int errorCode, string message, Exception innerException) : base(message, innerException) { ErrorCode = errorCode; }
    }
    public class ServicesInitializationException : Exception { public ServicesInitializationException(string message) : base(message) { } }
}

namespace Unity.Services.Authentication
{
    using Unity.Services.Core;

    public static class AuthenticationExtensions
    {
        public static InitializationOptions SetProfile(this InitializationOptions options, string profile) => options.SetOption("com.unity.services.authentication.profile", profile);
    }

    public class SignInOptions { public bool CreateAccount { get; set; } = true; }

    public interface IAuthenticationService
    {
        bool IsSignedIn { get; }
        bool IsAuthorized { get; }
        bool IsExpired { get; }
        bool SessionTokenExists { get; }
        string PlayerId { get; }
        string PlayerName { get; }
        string Profile { get; }
        string AccessToken { get; }
        event Action SignedIn;
        event Action SignedOut;
        event Action Expired;
        Task SignInAnonymouslyAsync(SignInOptions options = null);
        void SignOut(bool clearCredentials = false);
        void SwitchProfile(string profile);
        void ClearSessionToken();
    }

    /// <summary>Local stand-in: anonymous sign-in always succeeds with a per-process player id.</summary>
    public sealed class AuthenticationService : IAuthenticationService
    {
        public static IAuthenticationService Instance { get; } = new AuthenticationService();

        public bool IsSignedIn { get; private set; }
        public bool IsAuthorized => IsSignedIn;
        public bool IsExpired => false;
        public bool SessionTokenExists => false;
        public string PlayerId { get; private set; }
        public string PlayerName => Environment.UserName;
        public string Profile { get; private set; } = "default";
        public string AccessToken => null;
        public event Action SignedIn;
        public event Action SignedOut;
        public event Action Expired;

        public Task SignInAnonymouslyAsync(SignInOptions options = null)
        {
            if (!IsSignedIn)
            {
                IsSignedIn = true;
                PlayerId = $"kettle-{Environment.MachineName}-{Environment.ProcessId}";
                SignedIn?.Invoke();
            }
            return Task.CompletedTask;
        }

        public void SignOut(bool clearCredentials = false)
        {
            if (!IsSignedIn) return;
            IsSignedIn = false;
            SignedOut?.Invoke();
        }

        public void SwitchProfile(string profile) => Profile = profile;
        public void ClearSessionToken() { }
    }

    public class AuthenticationException : Unity.Services.Core.RequestFailedException
    {
        public AuthenticationException(int errorCode, string message) : base(errorCode, message) { }
    }
}
