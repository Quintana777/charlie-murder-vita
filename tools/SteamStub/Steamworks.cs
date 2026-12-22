// Charlie Murder Vita rebuild: an offline stand-in for Steamworks.NET (MIT licence, see LICENSE in the repository).
//
// The game's FNA.Steamworks.dll (the player's own Steam copy) puts XNA's GamerServices and Net on Steam through
// Steamworks.NET, which calls the native Steam client library. The Vita has no Steam: this assembly, named
// Steamworks.NET too, offers exactly the types and members FNA.Steamworks uses (listed by
// "GamePatch --refs FNA.Steamworks.dll Steamworks.NET") and answers as a Steam that is running but offline:
// one local player called "Player", no friends, no lobbies, no network, no leaderboards, no Steam achievements
// (the Vita build keeps its own, FNA's CMAchievements). Asynchronous calls return an empty handle, which
// FNA.Steamworks treats as "the call did not start", so no callback is ever pending.
// Written for this project from the member list; it contains no code of Steamworks.NET.
using System;

namespace Steamworks
{
	public struct AccountID_t
	{
		public uint m_AccountID;
		public AccountID_t(uint value) { m_AccountID = value; }
	}

	public struct AppId_t
	{
		public uint m_AppId;
		public AppId_t(uint value) { m_AppId = value; }
	}

	public struct SteamAPICall_t
	{
		public ulong m_SteamAPICall;
		public SteamAPICall_t(ulong value) { m_SteamAPICall = value; }
		public static readonly SteamAPICall_t Invalid = new SteamAPICall_t(0);
	}

	public struct SteamLeaderboard_t
	{
		public ulong m_SteamLeaderboard;
		public SteamLeaderboard_t(ulong value) { m_SteamLeaderboard = value; }
	}

	public struct SteamLeaderboardEntries_t
	{
		public ulong m_SteamLeaderboardEntries;
		public SteamLeaderboardEntries_t(ulong value) { m_SteamLeaderboardEntries = value; }
	}

	public struct CSteamID : IEquatable<CSteamID>
	{
		public ulong m_SteamID;
		public static readonly CSteamID Nil = new CSteamID(0);
		/* the local player: an individual account id 1 in the public universe (any non-zero id would do) */
		internal static readonly CSteamID Local = new CSteamID(0x0110000100000001UL);

		public CSteamID(ulong id) { m_SteamID = id; }
		public AccountID_t GetAccountID() { return new AccountID_t((uint) (m_SteamID & 0xFFFFFFFFUL)); }
		public static bool operator ==(CSteamID a, CSteamID b) { return a.m_SteamID == b.m_SteamID; }
		public static bool operator !=(CSteamID a, CSteamID b) { return a.m_SteamID != b.m_SteamID; }
		public bool Equals(CSteamID other) { return m_SteamID == other.m_SteamID; }
		public override bool Equals(object obj) { return obj is CSteamID other && Equals(other); }
		public override int GetHashCode() { return m_SteamID.GetHashCode(); }
		public override string ToString() { return m_SteamID.ToString(); }
	}

	public enum EChatMemberStateChange { k_EChatMemberStateChangeEntered = 1, k_EChatMemberStateChangeLeft = 2, k_EChatMemberStateChangeDisconnected = 4, k_EChatMemberStateChangeKicked = 8, k_EChatMemberStateChangeBanned = 16 }
	[Flags] public enum EFriendFlags { k_EFriendFlagNone = 0, k_EFriendFlagBlocked = 1, k_EFriendFlagFriendshipRequested = 2, k_EFriendFlagImmediate = 4, k_EFriendFlagClanMember = 8, k_EFriendFlagOnGameServer = 16, k_EFriendFlagRequestingFriendship = 128, k_EFriendFlagRequestingInfo = 256, k_EFriendFlagIgnored = 512, k_EFriendFlagIgnoredFriend = 1024, k_EFriendFlagAll = 65535 }
	public enum EFriendRelationship { k_EFriendRelationshipNone, k_EFriendRelationshipBlocked, k_EFriendRelationshipRequestRecipient, k_EFriendRelationshipFriend, k_EFriendRelationshipRequestInitiator, k_EFriendRelationshipIgnored, k_EFriendRelationshipIgnoredFriend }
	public enum EGamepadTextInputLineMode { k_EGamepadTextInputLineModeSingleLine, k_EGamepadTextInputLineModeMultipleLines }
	public enum EGamepadTextInputMode { k_EGamepadTextInputModeNormal, k_EGamepadTextInputModePassword }
	public enum ELeaderboardDataRequest { k_ELeaderboardDataRequestGlobal, k_ELeaderboardDataRequestGlobalAroundUser, k_ELeaderboardDataRequestFriends, k_ELeaderboardDataRequestUsers }
	public enum ELeaderboardUploadScoreMethod { k_ELeaderboardUploadScoreMethodNone, k_ELeaderboardUploadScoreMethodKeepBest, k_ELeaderboardUploadScoreMethodForceUpdate }
	public enum ELobbyComparison { k_ELobbyComparisonEqualToOrLessThan = -2, k_ELobbyComparisonLessThan = -1, k_ELobbyComparisonEqual = 0, k_ELobbyComparisonGreaterThan = 1, k_ELobbyComparisonEqualToOrGreaterThan = 2, k_ELobbyComparisonNotEqual = 3 }
	public enum ELobbyType { k_ELobbyTypePrivate, k_ELobbyTypeFriendsOnly, k_ELobbyTypePublic, k_ELobbyTypeInvisible }
	public enum ENotificationPosition { k_EPositionTopLeft, k_EPositionTopRight, k_EPositionBottomLeft, k_EPositionBottomRight }
	public enum EOverlayToStoreFlag { k_EOverlayToStoreFlag_None, k_EOverlayToStoreFlag_AddToCart, k_EOverlayToStoreFlag_AddToCartAndShow }
	public enum EP2PSend { k_EP2PSendUnreliable, k_EP2PSendUnreliableNoDelay, k_EP2PSendReliable, k_EP2PSendReliableWithBuffering }
	public enum EP2PSessionError { k_EP2PSessionErrorNone, k_EP2PSessionErrorNotRunningApp, k_EP2PSessionErrorNoRightsToApp, k_EP2PSessionErrorDestinationNotLoggedIn, k_EP2PSessionErrorTimeout }
	public enum EPersonaState { k_EPersonaStateOffline, k_EPersonaStateOnline, k_EPersonaStateBusy, k_EPersonaStateAway, k_EPersonaStateSnooze }
	public enum EResult { k_EResultOK = 1, k_EResultFail = 2, k_EResultNoConnection = 3 }

	public struct FriendGameInfo_t { public ulong m_gameID; public uint m_unGameIP; public ushort m_usGamePort; public ushort m_usQueryPort; public CSteamID m_steamIDLobby; }
	public struct GameLobbyJoinRequested_t { public CSteamID m_steamIDLobby; public CSteamID m_steamIDFriend; }
	public struct GameOverlayActivated_t { public byte m_bActive; }
	public struct GamepadTextInputDismissed_t { public bool m_bSubmitted; public uint m_unSubmittedText; }
	public struct LeaderboardEntry_t { public CSteamID m_steamIDUser; public int m_nGlobalRank; public int m_nScore; public int m_cDetails; }
	public struct LeaderboardFindResult_t { public SteamLeaderboard_t m_hSteamLeaderboard; public byte m_bLeaderboardFound; }
	public struct LeaderboardScoresDownloaded_t { public SteamLeaderboard_t m_hSteamLeaderboard; public SteamLeaderboardEntries_t m_hSteamLeaderboardEntries; public int m_cEntryCount; }
	public struct LobbyChatUpdate_t { public ulong m_ulSteamIDLobby; public ulong m_ulSteamIDUserChanged; public ulong m_ulSteamIDMakingChange; public uint m_rgfChatMemberStateChange; }
	public struct LobbyCreated_t { public EResult m_eResult; public ulong m_ulSteamIDLobby; }
	public struct LobbyDataUpdate_t { public ulong m_ulSteamIDLobby; public ulong m_ulSteamIDMember; public byte m_bSuccess; }
	public struct LobbyEnter_t { public ulong m_ulSteamIDLobby; public uint m_rgfChatPermissions; public bool m_bLocked; public uint m_EChatRoomEnterResponse; }
	public struct LobbyMatchList_t { public uint m_nLobbiesMatching; }
	public struct P2PSessionConnectFail_t { public CSteamID m_steamIDRemote; public byte m_eP2PSessionError; }
	public struct P2PSessionRequest_t { public CSteamID m_steamIDRemote; }
	public struct UserStatsReceived_t { public ulong m_nGameID; public EResult m_eResult; public CSteamID m_steamIDUser; }
	public struct UserStatsStored_t { public ulong m_nGameID; public EResult m_eResult; }

	/* Steam never sends anything, so a callback only keeps its delegate */
	public sealed class Callback<T>
	{
		public delegate void DispatchDelegate(T param);
		private DispatchDelegate func;
		public Callback(DispatchDelegate func, bool bGameServer = false) { this.func = func; }
		public static Callback<T> Create(DispatchDelegate func) { return new Callback<T>(func); }
		public static Callback<T> CreateGameServer(DispatchDelegate func) { return new Callback<T>(func, true); }
		public void Register(DispatchDelegate func) { this.func = func; }
		public void Unregister() { func = null; }
	}

	public sealed class CallResult<T>
	{
		public delegate void APIDispatchDelegate(T param, bool bIOFailure);
		private APIDispatchDelegate func;
		public CallResult(APIDispatchDelegate func = null) { this.func = func; }
		public static CallResult<T> Create(APIDispatchDelegate func = null) { return new CallResult<T>(func); }
		public void Set(SteamAPICall_t hAPICall, APIDispatchDelegate func = null) { if (func != null) this.func = func; }
		public bool IsActive() { return false; }
		public void Cancel() { }
	}

	public static class SteamAPI
	{
		public static bool Init() { return true; }
		public static void Shutdown() { }
		public static void RunCallbacks() { }
		public static bool IsSteamRunning() { return true; }
	}

	public static class SteamUser
	{
		public static CSteamID GetSteamID() { return CSteamID.Local; }
	}

	public static class SteamFriends
	{
		public static string GetPersonaName() { return "Player"; }
		public static string GetFriendPersonaName(CSteamID steamIDFriend) { return steamIDFriend == CSteamID.Local ? "Player" : string.Empty; }
		public static string GetPlayerNickname(CSteamID steamIDPlayer) { return null; }
		public static EPersonaState GetFriendPersonaState(CSteamID steamIDFriend) { return steamIDFriend == CSteamID.Local ? EPersonaState.k_EPersonaStateOnline : EPersonaState.k_EPersonaStateOffline; }
		public static EFriendRelationship GetFriendRelationship(CSteamID steamIDFriend) { return EFriendRelationship.k_EFriendRelationshipNone; }
		public static int GetFriendCount(EFriendFlags iFriendFlags) { return 0; }
		public static CSteamID GetFriendByIndex(int iFriend, EFriendFlags iFriendFlags) { return CSteamID.Nil; }
		public static bool GetFriendGamePlayed(CSteamID steamIDFriend, out FriendGameInfo_t pFriendGameInfo) { pFriendGameInfo = default(FriendGameInfo_t); return false; }
		public static bool SetRichPresence(string pchKey, string pchValue) { return true; }
		public static void ClearRichPresence() { }
		public static void ActivateGameOverlay(string pchDialog) { }
		public static void ActivateGameOverlayToUser(string pchDialog, CSteamID steamID) { }
		public static void ActivateGameOverlayToStore(AppId_t nAppID, EOverlayToStoreFlag eFlag) { }
	}

	public static class SteamMatchmaking
	{
		public static SteamAPICall_t CreateLobby(ELobbyType eLobbyType, int cMaxMembers) { return SteamAPICall_t.Invalid; }
		public static SteamAPICall_t JoinLobby(CSteamID steamIDLobby) { return SteamAPICall_t.Invalid; }
		public static SteamAPICall_t RequestLobbyList() { return SteamAPICall_t.Invalid; }
		public static void LeaveLobby(CSteamID steamIDLobby) { }
		public static CSteamID GetLobbyByIndex(int iLobby) { return CSteamID.Nil; }
		public static CSteamID GetLobbyMemberByIndex(CSteamID steamIDLobby, int iMember) { return CSteamID.Nil; }
		public static CSteamID GetLobbyOwner(CSteamID steamIDLobby) { return CSteamID.Nil; }
		public static int GetLobbyMemberLimit(CSteamID steamIDLobby) { return 0; }
		public static int GetNumLobbyMembers(CSteamID steamIDLobby) { return 0; }
		public static string GetLobbyData(CSteamID steamIDLobby, string pchKey) { return string.Empty; }
		public static bool SetLobbyData(CSteamID steamIDLobby, string pchKey, string pchValue) { return false; }
		public static bool SetLobbyJoinable(CSteamID steamIDLobby, bool bLobbyJoinable) { return false; }
		public static void AddRequestLobbyListFilterSlotsAvailable(int nSlotsAvailable) { }
		public static void AddRequestLobbyListNumericalFilter(string pchKeyToMatch, int nValueToMatch, ELobbyComparison eComparisonType) { }
	}

	public static class SteamNetworking
	{
		public static bool AcceptP2PSessionWithUser(CSteamID steamIDRemote) { return false; }
		public static bool CloseP2PSessionWithUser(CSteamID steamIDRemote) { return true; }
		public static bool IsP2PPacketAvailable(out uint pcubMsgSize, int nChannel = 0) { pcubMsgSize = 0; return false; }
		public static bool ReadP2PPacket(byte[] pubDest, uint cubDest, out uint pcubMsgSize, out CSteamID psteamIDRemote, int nChannel = 0) { pcubMsgSize = 0; psteamIDRemote = CSteamID.Nil; return false; }
		public static bool SendP2PPacket(CSteamID steamIDRemote, byte[] pubData, uint cubData, EP2PSend eP2PSendType, int nChannel = 0) { return false; }
	}

	public static class SteamUserStats
	{
		public static bool RequestCurrentStats() { return true; }
		public static SteamAPICall_t RequestUserStats(CSteamID steamIDUser) { return SteamAPICall_t.Invalid; }
		public static bool StoreStats() { return true; }
		public static bool SetAchievement(string pchName) { return true; }
		public static uint GetNumAchievements() { return 0; }
		public static string GetAchievementName(uint iAchievement) { return string.Empty; }
		public static string GetAchievementDisplayAttribute(string pchName, string pchKey) { return string.Empty; }
		public static int GetAchievementIcon(string pchName) { return 0; }
		public static bool GetUserAchievementAndUnlockTime(CSteamID steamIDUser, string pchName, out bool pbAchieved, out uint punUnlockTime) { pbAchieved = false; punUnlockTime = 0; return false; }
		public static SteamAPICall_t FindLeaderboard(string pchLeaderboardName) { return SteamAPICall_t.Invalid; }
		public static SteamAPICall_t DownloadLeaderboardEntries(SteamLeaderboard_t hSteamLeaderboard, ELeaderboardDataRequest eLeaderboardDataRequest, int nRangeStart, int nRangeEnd) { return SteamAPICall_t.Invalid; }
		public static SteamAPICall_t UploadLeaderboardScore(SteamLeaderboard_t hSteamLeaderboard, ELeaderboardUploadScoreMethod eLeaderboardUploadScoreMethod, int nScore, int[] pScoreDetails, int cScoreDetailsCount) { return SteamAPICall_t.Invalid; }
		public static int GetLeaderboardEntryCount(SteamLeaderboard_t hSteamLeaderboard) { return 0; }
		public static bool GetDownloadedLeaderboardEntry(SteamLeaderboardEntries_t hSteamLeaderboardEntries, int index, out LeaderboardEntry_t pLeaderboardEntry, int[] pDetails, int cDetailsMax) { pLeaderboardEntry = default(LeaderboardEntry_t); return false; }
	}

	public static class SteamUtils
	{
		public static AppId_t GetAppID() { return new AppId_t(405290); }
		public static bool GetImageSize(int iImage, out uint pnWidth, out uint pnHeight) { pnWidth = 0; pnHeight = 0; return false; }
		public static bool GetImageRGBA(int iImage, byte[] pubDest, int nDestBufferSize) { return false; }
		public static void SetOverlayNotificationPosition(ENotificationPosition eNotificationPosition) { }
		public static bool ShowGamepadTextInput(EGamepadTextInputMode eInputMode, EGamepadTextInputLineMode eLineInputMode, string pchDescription, uint unCharMax, string pchExistingText) { return false; }
		public static bool GetEnteredGamepadTextInput(out string pchText, uint cchText) { pchText = string.Empty; return false; }
	}
}
