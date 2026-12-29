using Godot;
using Steamworks;
using System.Collections.Generic;
using System;
using System.Runtime.InteropServices;
//this was painfull to make
public partial class SteamManager : Node
{
	private const int SlotCount = 3;
	private CSteamID _lobbyId;
	private CallResult<LobbyCreated_t> _lobbyCreated;
	private CallResult<LobbyEnter_t> _lobbyEntered;
	private CallResult<LobbyMatchList_t> _lobbyList;
	private Callback<LobbyChatMsg_t> _chatMsg;
	[Export] public PackedScene PlayerScene;
	private readonly Dictionary<ulong, Player> _players = new();
	private Callback<LobbyChatUpdate_t> _lobbyUpdate;
	private Player _local;
	private Callback<SteamNetworkingMessagesSessionRequest_t> _sessionReq;
	private const int ChunkSize = 200_000;
	private const int ModelChannel = 1;
	private const int BodyChannel = 2;
	private const int SlideChannel = 3;
	private const int PlaceChannel = 4;
	private const int MoveChannel = 5;
	private const int MaxModelSize = 20_000_000;
	private const int ModelHeaderSize = 20;
	//private string _handled = "";

	private class Transfer { public byte[] Data; public int Received; public float Scale; public float YRot; }
	private readonly Dictionary<(ulong id, int slot), float> _yrots = new();
	private readonly Dictionary<(ulong id, int slot), Transfer> _incoming = new();   // in progress
	private readonly Dictionary<(ulong id, int slot), byte[]> _models = new();       // finished
	private readonly Dictionary<(ulong id, int slot), float> _scales = new();
	private readonly Queue<(ulong to, byte[] pkt)> _sendQueue = new();
	private Callback<LobbyDataUpdate_t> _lobbyData;
	private string _state = "";
	private bool _readySent;
	private string _pendingCode;
	public bool _inGame = false;
	public event Action<ulong, string> PlayerJoined;
	public event Action<ulong> PlayerLeft;
	public event Action<byte[]> BodiesReceived;
	public event Action<float> SlideReceived;
	public event Action<ulong, byte[]> PlaceReceived;
	public event Action<ulong, byte[]> MoveReceived;
	private readonly HashSet<ulong> _members = new();
	private Callback<GameLobbyJoinRequested_t> _joinRequest;

	public override void _Ready()
	{
		_lobbyCreated = CallResult<LobbyCreated_t>.Create(OnLobbyCreated);
		_lobbyEntered = CallResult<LobbyEnter_t>.Create(OnLobbyEntered);
		_lobbyList = CallResult<LobbyMatchList_t>.Create(OnLobbyList);
		_lobbyData = Callback<LobbyDataUpdate_t>.Create(OnLobbyData);
		if (!SteamAPI.Init())
		{
			GD.PrintErr("Steam init failed. Is Steam running?");
			return;
		}
		GD.Print("Hello, " + SteamFriends.GetPersonaName());
		_chatMsg = Callback<LobbyChatMsg_t>.Create(OnChatMsg);
		_lobbyUpdate = Callback<LobbyChatUpdate_t>.Create(_ => { RefreshMembers(); RefreshPlayers(); });
		_sessionReq = Callback<SteamNetworkingMessagesSessionRequest_t>.Create(r =>
			SteamNetworkingMessages.AcceptSessionWithUser(ref r.m_identityRemote));

		_joinRequest = Callback<GameLobbyJoinRequested_t>.Create(r =>
		{
			JoinLobby(r.m_steamIDLobby.m_SteamID);
			GetTree().ChangeSceneToFile("res://scenes/lobby/lobby.tscn");
		});
	}

	private List<ulong> OtherMembers()
	{
		var list = new List<ulong>();
		ulong me = SteamUser.GetSteamID().m_SteamID;
		int n = SteamMatchmaking.GetNumLobbyMembers(_lobbyId);
		for (int i = 0; i < n; i++)
		{
			ulong id = SteamMatchmaking.GetLobbyMemberByIndex(_lobbyId, i).m_SteamID;
			if (id != me) list.Add(id);
		}
		return list;
	}

	// Everyone in the lobby, in the same order on every client
	public List<ulong> AllMembers()
	{
		var list = OtherMembers();
		list.Add(SteamUser.GetSteamID().m_SteamID);
		list.Sort();
		return list;
	}

	private int ExpectedSize(ulong id, int slot)
	{
		string s = SteamMatchmaking.GetLobbyMemberData(_lobbyId, new CSteamID(id), "modelsize" + slot);
		return int.TryParse(s, out var v) ? v : -1;   // -1 = not announced yet
	}

	private void BeginModelExchange()
	{
		var session = GetNode<GameSession>("/root/GameSession");
		_readySent = false;

		session.ModelScales ??= new float[SlotCount];
		session.YRots ??= new float[SlotCount];

		for (int slot = 0; slot < SlotCount; slot++) SendModel(slot);
	}

	public void SendModel(int slot)
	{
		var session = GetNode<GameSession>("/root/GameSession");
		ulong me = SteamUser.GetSteamID().m_SteamID;
		string path = (session.ModelPaths != null && slot < session.ModelPaths.Length)
			? session.ModelPaths[slot]
			: null;
		float scale = (slot < session.ModelScales.Length) ? session.ModelScales[slot] : 1f;
		float yrot = (slot < session.YRots.Length) ? session.YRots[slot] : 0f;

		byte[] model = string.IsNullOrEmpty(path)
			? Array.Empty<byte>()
			: Godot.FileAccess.GetFileAsBytes(path);
		if (model.Length > MaxModelSize) model = Array.Empty<byte>();

		_models[(me, slot)] = model;
		_scales[(me, slot)] = scale;
		_yrots[(me, slot)] = yrot;

		// announce the size per slot first, so receivers know what to expect
		SteamMatchmaking.SetLobbyMemberData(_lobbyId, "modelsize" + slot, model.Length.ToString());

		foreach (int off in Offsets(model.Length))
		{
			int len = Math.Min(ChunkSize, model.Length - off);
			byte[] pkt = new byte[ModelHeaderSize + len];
			BitConverter.GetBytes(model.Length).CopyTo(pkt, 0);
			BitConverter.GetBytes(off).CopyTo(pkt, 4);
			BitConverter.GetBytes(scale).CopyTo(pkt, 8);
			BitConverter.GetBytes(yrot).CopyTo(pkt, 12);
			BitConverter.GetBytes(slot).CopyTo(pkt, 16);
			Buffer.BlockCopy(model, off, pkt, ModelHeaderSize, len);
			foreach (var id in OtherMembers()) _sendQueue.Enqueue((id, pkt));
		}
	}

	private void ReceiveModels()
	{
		IntPtr[] msgs = new IntPtr[32];
		int n = SteamNetworkingMessages.ReceiveMessagesOnChannel(ModelChannel, msgs, msgs.Length);
		for (int i = 0; i < n; i++)
		{
			var m = Marshal.PtrToStructure<SteamNetworkingMessage_t>(msgs[i]);
			byte[] data = new byte[m.m_cbSize];
			Marshal.Copy(m.m_pData, data, 0, m.m_cbSize);
			ulong from = m.m_identityPeer.GetSteamID().m_SteamID;
			SteamNetworkingMessage_t.Release(msgs[i]);

			if (data.Length < ModelHeaderSize) continue;
			int total = BitConverter.ToInt32(data, 0);
			int off = BitConverter.ToInt32(data, 4);
			float scale = BitConverter.ToSingle(data, 8);
			float yrot = BitConverter.ToSingle(data, 12);
			int slot = BitConverter.ToInt32(data, 16);
			if (slot < 0 || slot >= SlotCount) continue;

			int len = data.Length - ModelHeaderSize;
			if (total <= 0 || total > MaxModelSize || off < 0 || off + len > total) continue;

			if (!_incoming.TryGetValue((from, slot), out var t))
				_incoming[(from, slot)] = t = new Transfer { Data = new byte[total], Scale = scale, YRot = yrot };

			Buffer.BlockCopy(data, ModelHeaderSize, t.Data, off, len);
			t.Received += len;
			if (t.Received >= t.Data.Length)
			{
				_models[(from, slot)] = t.Data;
				_scales[(from, slot)] = t.Scale;
				_yrots[(from, slot)] = t.YRot;
				_incoming.Remove((from, slot));
			}
		}
	}

	// Host -> everyone. Unreliable: a lost packet is replaced by the next one
	public void SendBodies(byte[] data)
	{
		foreach (var id in OtherMembers()) SendTo(id, data, BodyChannel);
	}

	// Aiming player -> host
	public void SendSlide(float yaw) =>
		SendTo(SteamMatchmaking.GetLobbyOwner(_lobbyId).m_SteamID, BitConverter.GetBytes(yaw), SlideChannel);

	// Player placing a model -> host. The final position is reliable, so it can't get lost
	public void SendPlace(byte[] data, bool reliable) =>
		SendTo(SteamMatchmaking.GetLobbyOwner(_lobbyId).m_SteamID, data, PlaceChannel, reliable);

	// Fighting player -> host. Unreliable: a lost packet is replaced by the next one
	public void SendMove(byte[] data) =>
		SendTo(SteamMatchmaking.GetLobbyOwner(_lobbyId).m_SteamID, data, MoveChannel);

	// Who controls the slide (0 = nobody). Only the host can change it, everyone can read it
	public void SetAimer(ulong id) =>
		SteamMatchmaking.SetLobbyData(_lobbyId, "aimer", id.ToString());

	public ulong Aimer() =>
		ulong.TryParse(SteamMatchmaking.GetLobbyData(_lobbyId, "aimer"), out var v) ? v : 0;

	// Shared board: only the host can write it, everyone can read it
	public void SetLobby(string key, string value) => SteamMatchmaking.SetLobbyData(_lobbyId, key, value);
	public string GetLobby(string key) => SteamMatchmaking.GetLobbyData(_lobbyId, key);

	// Personal note: each player writes only their own, everyone can read it
	public void SetMine(string key, string value) => SteamMatchmaking.SetLobbyMemberData(_lobbyId, key, value);
	public string GetOf(ulong id, string key) => SteamMatchmaking.GetLobbyMemberData(_lobbyId, new CSteamID(id), key);

	private void SendTo(ulong to, byte[] data, int channel, bool reliable = false)
	{
		var ident = new SteamNetworkingIdentity();
		ident.SetSteamID(new CSteamID(to));
		var h = GCHandle.Alloc(data, GCHandleType.Pinned);
		try
		{
			SteamNetworkingMessages.SendMessageToUser(ref ident, h.AddrOfPinnedObject(), (uint)data.Length,
				reliable ? Constants.k_nSteamNetworkingSend_Reliable : Constants.k_nSteamNetworkingSend_Unreliable, channel);
		}
		finally { h.Free(); }
	}

	private void ReceiveChannel(int channel, Action<ulong, byte[]> handle)
	{
		IntPtr[] msgs = new IntPtr[32];
		int n = SteamNetworkingMessages.ReceiveMessagesOnChannel(channel, msgs, msgs.Length);
		for (int i = 0; i < n; i++)
		{
			var m = Marshal.PtrToStructure<SteamNetworkingMessage_t>(msgs[i]);
			byte[] data = new byte[m.m_cbSize];
			Marshal.Copy(m.m_pData, data, 0, m.m_cbSize);
			ulong from = m.m_identityPeer.GetSteamID().m_SteamID;
			SteamNetworkingMessage_t.Release(msgs[i]);
			handle(from, data);
		}
	}

	private void ReceiveBodies()
	{
		ReceiveChannel(BodyChannel, (from, data) =>
		{
			if (from == SteamMatchmaking.GetLobbyOwner(_lobbyId).m_SteamID) BodiesReceived?.Invoke(data); // only trust the host
		});
		ReceiveChannel(SlideChannel, (from, data) =>
		{
			if (!IsHost() || from != Aimer() || data.Length != 4) return; // only the player whose turn it is
			float yaw = BitConverter.ToSingle(data, 0);
			if (float.IsFinite(yaw)) SlideReceived?.Invoke(yaw);
		});
		ReceiveChannel(PlaceChannel, (from, data) =>
		{
			if (IsHost()) PlaceReceived?.Invoke(from, data);
		});
		ReceiveChannel(MoveChannel, (from, data) =>
		{
			if (IsHost()) MoveReceived?.Invoke(from, data);
		});
	}

	private IEnumerable<int> Offsets(int total)
	{
		for (int o = 0; o < total; o += ChunkSize) yield return o;
	}

	private void PumpSendQueue()
	{
		for (int i = 0; i < 2 && _sendQueue.Count > 0; i++)
		{
			var (to, pkt) = _sendQueue.Dequeue();
			var ident = new SteamNetworkingIdentity();
			ident.SetSteamID(new CSteamID(to));
			var h = GCHandle.Alloc(pkt, GCHandleType.Pinned);
			EResult res;
			try
			{
				res = SteamNetworkingMessages.SendMessageToUser(ref ident, h.AddrOfPinnedObject(),
					(uint)pkt.Length, Constants.k_nSteamNetworkingSend_Reliable, ModelChannel);
			}
			finally { h.Free(); }

			if (res != EResult.k_EResultOK)
			{
				//GD.Print("send failed: " + res);
				_sendQueue.Enqueue((to, pkt));   // retry later (order doesn't matter, offsets are in the header)
				break;                            // stop for this frame, let the buffer drain
			}
		}
	}

	public void HostLobby(string code = null)
	{
		_pendingCode = code;
		_lobbyCreated.Set(SteamMatchmaking.CreateLobby(ELobbyType.k_ELobbyTypeInvisible, 4));
	}

	private string GenerateCode()
	{
		const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // no 0/O/1/I confusion
		var rng = new System.Random();
		string code = "";
		for (int i = 0; i < 4; i++) code += chars[rng.Next(chars.Length)];
		return code;
	}

	private void RefreshMembers()
	{
		int n = SteamMatchmaking.GetNumLobbyMembers(_lobbyId);
		var present = new HashSet<ulong>();
		for (int i = 0; i < n; i++)
		{
			ulong id = SteamMatchmaking.GetLobbyMemberByIndex(_lobbyId, i).m_SteamID;
			present.Add(id);
			if (_members.Add(id))
				PlayerJoined?.Invoke(id, SteamFriends.GetFriendPersonaName(new CSteamID(id)));
		}
		foreach (var id in new List<ulong>(_members))
			if (!present.Contains(id))
			{
				_members.Remove(id);
				PlayerLeft?.Invoke(id);
			}
	}

	public void RefreshPlayers()
	{
		if (!_inGame) return;
		ulong me = SteamUser.GetSteamID().m_SteamID;
		int n = SteamMatchmaking.GetNumLobbyMembers(_lobbyId);
		var present = new HashSet<ulong>();

		for (int i = 0; i < n; i++)
		{
			ulong id = SteamMatchmaking.GetLobbyMemberByIndex(_lobbyId, i).m_SteamID;
			present.Add(id);
			if (_players.ContainsKey(id)) continue;

			var p = PlayerScene.Instantiate<Player>();
			p.SteamId = id;
			p.IsLocal = id == me;
			var spawn = GetTree().GetFirstNodeInGroup("spawn") as Marker3D;
			GD.Print(spawn == null ? "NO SPAWN" : "ok");  // must be set BEFORE AddChild
			p.Position = (spawn.GlobalPosition + new Vector3(i * 2, 0, 0));
			GetTree().CurrentScene.AddChild(p);
			_players[id] = p;
			//PlayerJoined?.Invoke(id, SteamFriends.GetFriendPersonaName(new CSteamID(id)));
			if (p.IsLocal) _local = p;
		}

		foreach (var id in new List<ulong>(_players.Keys))
			if (!present.Contains(id))
			{
				_players[id].QueueFree();
				_players.Remove(id);
			//	PlayerLeft?.Invoke(id);
			}
	}

	public override void _PhysicsProcess(double delta)
	{
		if (_local == null) return;

		float[] state = { _local.Position.X, _local.Position.Y, _local.Position.Z, _local.Rotation.Y };
		byte[] data = new byte[16];
		Buffer.BlockCopy(state, 0, data, 0, 16);

		var h = GCHandle.Alloc(data, GCHandleType.Pinned);
		try
		{
			foreach (var id in _players.Keys)
			{
				if (_players[id].IsLocal) continue;
				var ident = new SteamNetworkingIdentity();
				ident.SetSteamID(new CSteamID(id));
				SteamNetworkingMessages.SendMessageToUser(ref ident, h.AddrOfPinnedObject(), 16,
					Constants.k_nSteamNetworkingSend_Unreliable, 0);
			}
		}
		finally { h.Free(); }
	}

	public void StartLoading()
	{
		// one shared random number per match, set before "state" so everyone has it in time
		SteamMatchmaking.SetLobbyData(_lobbyId, "seed", System.Random.Shared.Next().ToString());
		SetLobby("double_wins", MostWant("vote_double") ? "1" : "0"); // the vote is closed
		SteamMatchmaking.SetLobbyData(_lobbyId, "state", "loading");
	}

	// How many players voted yes ("1") on their personal note
	public int Votes(string key)
	{
		int yes = 0;
		foreach (ulong id in AllMembers())
			if (GetOf(id, key) == "1") yes++;
		return yes;
	}

	// More than half. A tie counts as no
	public bool MostWant(string key) => Votes(key) * 2 > AllMembers().Count;

	// Same value on every client
	public int MatchSeed() =>
		int.TryParse(SteamMatchmaking.GetLobbyData(_lobbyId, "seed"), out var v) ? v : 0;

	private void OnLobbyData(LobbyDataUpdate_t r)
	{
		string s = SteamMatchmaking.GetLobbyData(_lobbyId, "state");
		if (s == _state) return;      // member-data updates also fire this callback
		_state = s;
		if (s == "loading")
		{
			GetTree().ChangeSceneToFile("res://scenes/loading/loading.tscn");
			BeginModelExchange();
		}
		else if (s == "start")
		{
			GetTree().ChangeSceneToFile("res://scenes/game/KikiRicky/kr_map.tscn");
		}
	}

	public bool AllModelsReceived()
	{
		foreach (var id in OtherMembers())
		{
			for (int slot = 0; slot < SlotCount; slot++)
			{
				int exp = ExpectedSize(id, slot);
				if (exp < 0) return false;
				// compare sizes, so an old model doesn't count as the new one
				if (exp > 0 && (!_models.TryGetValue((id, slot), out var b) || b.Length != exp)) return false;
			}
		}
		return true;
	}

	public float Progress()
	{
		long want = 0, got = 0;
		foreach (var id in OtherMembers())
		{
			for (int slot = 0; slot < SlotCount; slot++)
			{
				int exp = ExpectedSize(id, slot);
				if (exp <= 0) continue;
				want += exp;
				got += _models.ContainsKey((id, slot))
					? exp
					: (_incoming.TryGetValue((id, slot), out var t) ? t.Received : 0);
			}
		}
		return want == 0 ? 1f : (float)got / want;
	}

	public void SetKrReady(bool ready) =>
		SteamMatchmaking.SetLobbyMemberData(_lobbyId, "kr_ready", ready ? "1" : "0");

	public bool IsHost() =>
		SteamMatchmaking.GetLobbyOwner(_lobbyId) == SteamUser.GetSteamID();

	public bool EveryoneReady(string key = "ready")
	{
		int n = SteamMatchmaking.GetNumLobbyMembers(_lobbyId);
		for (int i = 0; i < n; i++)
		{
			var id = SteamMatchmaking.GetLobbyMemberByIndex(_lobbyId, i);
			if (SteamMatchmaking.GetLobbyMemberData(_lobbyId, id, key) != "1") return false;
		}
		return true;
	}

	private void OnLobbyCreated(LobbyCreated_t r, bool ioFailure)
	{
		if (ioFailure || r.m_eResult != EResult.k_EResultOK)
		{
			GD.PrintErr("Lobby creation failed: " + r.m_eResult);
			return;
		}
		_lobbyId = new CSteamID(r.m_ulSteamIDLobby);
		SteamMatchmaking.SetLobbyData(_lobbyId, "game", "matte_test"); // your private tag
		//const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // no 0/O/1/I confusion
		string code = string.IsNullOrWhiteSpace(_pendingCode) ? GenerateCode() : _pendingCode.Trim().ToUpper();

		SteamMatchmaking.SetLobbyData(_lobbyId, "code", code);
		GD.Print("Lobby code: " + code);
		DisplayServer.ClipboardSet(code);
		RefreshMembers();
		RefreshPlayers();
	}

	public void InviteFriends()
	{
		GD.Print("Overlay attivo: " + SteamUtils.IsOverlayEnabled());
		GD.Print("Lobby ID: " + _lobbyId.m_SteamID);
		SteamFriends.ActivateGameOverlayInviteDialog(_lobbyId);
	}

	public void JoinByCode(string code)
	{
		SteamMatchmaking.AddRequestLobbyListStringFilter("code", code.ToUpper(), ELobbyComparison.k_ELobbyComparisonEqual);
		SteamMatchmaking.AddRequestLobbyListStringFilter("game", "matte_test", ELobbyComparison.k_ELobbyComparisonEqual);
		SteamMatchmaking.AddRequestLobbyListDistanceFilter(ELobbyDistanceFilter.k_ELobbyDistanceFilterWorldwide);
		_lobbyList.Set(SteamMatchmaking.RequestLobbyList());
	}

	private void OnLobbyList(LobbyMatchList_t r, bool ioFailure)
	{
		if (ioFailure || r.m_nLobbiesMatching == 0)
		{
			GD.PrintErr("No lobby with that code");
			return;
		}
		JoinLobby(SteamMatchmaking.GetLobbyByIndex(0).m_SteamID);
	}

	public void JoinLobby(ulong id)
	{
		_lobbyEntered.Set(SteamMatchmaking.JoinLobby(new CSteamID(id)));
	}

	private void OnLobbyEntered(LobbyEnter_t r, bool ioFailure)
	{
		if (ioFailure || r.m_EChatRoomEnterResponse != (uint)EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess)
		{
			GD.PrintErr("Join failed: " + r.m_EChatRoomEnterResponse);
			return;
		}
		_lobbyId = new CSteamID(r.m_ulSteamIDLobby);
		GD.Print("Joined lobby " + _lobbyId.m_SteamID);
		RefreshMembers();
		RefreshPlayers();
	}

	public byte[] GetModel(ulong id, int slot, out float scale, out float yrot)
	{
		scale = _scales.TryGetValue((id, slot), out var s) ? s : 1f;
		yrot = _yrots.TryGetValue((id, slot), out var y) ? y : 0f;
		return _models.TryGetValue((id, slot), out var b) && b.Length > 0 ? b : null;
	}

	public override void _Process(double delta)
	{
		SteamAPI.RunCallbacks();
		ReceiveModels();
		ReceiveBodies();
		PumpSendQueue();
		if (_state == "loading")
		{
			if (!_readySent && _sendQueue.Count == 0 && AllModelsReceived())
			{
				SteamMatchmaking.SetLobbyMemberData(_lobbyId, "ready", "1");
				_readySent = true;
			}
			if (SteamMatchmaking.GetLobbyOwner(_lobbyId) == SteamUser.GetSteamID() && EveryoneReady())
				SteamMatchmaking.SetLobbyData(_lobbyId, "state", "start");
		}
		IntPtr[] msgs = new IntPtr[32];
		int n = SteamNetworkingMessages.ReceiveMessagesOnChannel(0, msgs, msgs.Length);
		for (int i = 0; i < n; i++)
		{
			var m = Marshal.PtrToStructure<SteamNetworkingMessage_t>(msgs[i]);
			byte[] data = new byte[m.m_cbSize];
			Marshal.Copy(m.m_pData, data, 0, m.m_cbSize);
			ulong from = m.m_identityPeer.GetSteamID().m_SteamID;
			SteamNetworkingMessage_t.Release(msgs[i]);   // always release

			if (data.Length < 16 || !_players.TryGetValue(from, out var p) || p.IsLocal) continue;
			float[] s = new float[4];
			Buffer.BlockCopy(data, 0, s, 0, 16);
			p.Position = new Vector3(s[0], s[1], s[2]);
			p.Rotation = new Vector3(0, s[3], 0);
		}
	}

	public override void _ExitTree()
	{
		SteamAPI.Shutdown();
	}

	public void SendChat(string text)
	{
		byte[] data = System.Text.Encoding.UTF8.GetBytes(text);
		SteamMatchmaking.SendLobbyChatMsg(_lobbyId, data, data.Length);
	}

	private void OnChatMsg(LobbyChatMsg_t r)
	{
		byte[] buf = new byte[4096];
		int len = SteamMatchmaking.GetLobbyChatEntry(
			new CSteamID(r.m_ulSteamIDLobby), (int)r.m_iChatID,
			out CSteamID sender, buf, buf.Length, out EChatEntryType type);

		string text = System.Text.Encoding.UTF8.GetString(buf, 0, len);
		GD.Print(SteamFriends.GetFriendPersonaName(sender) + ": " + text);
	}

	public override void _UnhandledInput(InputEvent e)
	{
		//if (e is InputEventKey { Pressed: true, Keycode: Key.H }) HostLobby();
		//if (e is InputEventKey { Pressed: true, Keycode: Key.J })
		//	JoinLobby(ulong.Parse(DisplayServer.ClipboardGet()));
		if (e is InputEventKey { Pressed: true, Keycode: Key.T })
			SendChat("hello from " + SteamFriends.GetPersonaName());
		if (e.IsActionPressed("ui_cancel")) GetTree().Quit();
		if (e is InputEventKey { Pressed: true, Keycode: Key.G })
			GetTree().ChangeSceneToFile("res://scenes/test/testscene.tscn");
		if (e is InputEventKey { Pressed: true, Keycode: Key.Tab })
			GetNode<SettingsManager>("/root/SettingsManager").Toggle();
	}
}
