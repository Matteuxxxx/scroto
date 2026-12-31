using Godot;
using Steamworks;
using System.Collections.Generic;

// Fight arena: every player drives their own model and tries to push the others off.
// Clients only send which way they want to go, the host moves the bodies
public partial class KikiRicky
{
	private const float FightSpeed = 4f;             // meters per second
	private const float FightPush = 20f;             // how hard a moving fighter accelerates and shoves
	private const float FightBrake = 6f;             // grip when standing still: lower = easier to push away
	private const float FightTurn = 12f;             // how fast the model turns to where its camera looks
	private const float FightCamDistance = 3f;
	private const float FightCamHeight = 0.5f;       // looks a bit above the model
	private const int MoveBytes = 16;                // packet number + direction + angle
	private const int MoveTimeout = 30;              // physics ticks without news before a fighter stops
	private float _floorSide = 16f;
	private struct Move { public int Seq; public int Tick; public Vector2 Dir; public float Yaw; }
	private readonly Dictionary<ulong, Move> _moves = new(); // host: last wish of every player
	private readonly Dictionary<ulong, int> _fightSlot = new(); // which model each player is fighting with
	private int _moveSeq;                            // sent packets
	private bool _fighting;                          // my model is still in the arena

	// The match starts here: the last one standing plays first, the first to fall plays last
	private const float FightEndDelay = 2f;          // seconds to enjoy the win before going to the pyramid
	private readonly List<ulong> _fallen = new();    // host: who is out, first to fall first
	private float _endTimer;                         // host
	private bool _fightOver;                         // true once this PC is on the pyramid
	private string FightKey(string state) => _steam.MatchSeed() + "|" + state; // the seed ignores old matches

	// Everyone, every frame: follows what the host decided
	private void ReadFight()
	{
		if (_fightOver) return;
		string state = _steam.GetLobby("fight");
		if (state == FightKey("end")) EndFight();
		else if (!fight && state == FightKey("start")) LoadFightScene();
		else if (!fight && _steam.IsHost() && EveryoneLoaded()) _steam.SetLobby("fight", FightKey("start"));
	}

	private bool EveryoneLoaded()
	{
		foreach (ulong id in _steam.AllMembers())
			if (_steam.GetOf(id, "fight_ready") != _steam.MatchSeed().ToString()) return false;
		return true;
	}

	private void LoadFightScene()
	{
		StopPlacing();
		_nextMove = false;
		CloseDice();
		Release();
		foreach (ulong id in _steam.AllMembers())
		{
			_fightSlot[id] = 0;
		}
		fight = true;
		ClearBodies();
		SpawnPlayerModels();
		StartFight();
		SetAiming(false);                              // switches to the arena camera
	}

	// Everyone: back to the pyramid, where the turns begin
	private void EndFight()
	{
		fight = _fighting = false;
		_fightOver = true;
		ClearBodies();
		SpawnPlayerModels();
		SetAiming(false);                              // switches to the main camera
	}

	private void ClearBodies()
	{
		foreach (var rb in _bodies.Values) rb.QueueFree();
		_bodies.Clear();
		_targets.Clear();
		_active.Clear();
		_modelIds.Clear();
	}

	// Host only: notes who fell, and ends the fight when at most one is left
	private void CheckFallen(float delta)
	{
		var present = _steam.AllMembers();
		foreach (ulong player in _moves.Keys)
		{
			var rb = Fighter(player);
			if (_fallen.Contains(player) || (present.Contains(player) && InArena(rb))) continue;
			_fallen.Add(player);
			if (rb != null) rb.CollisionLayer = rb.CollisionMask = 0; // falls through the pyramid
		}
		if (_moves.Count - _fallen.Count > 1) return;
		_endTimer -= delta;
		if (_endTimer <= 0f) FinishFight(present);
	}

	private void FinishFight(List<ulong> present)
	{
		
		var order = new List<ulong>();
		foreach (ulong player in _moves.Keys)
			if (!_fallen.Contains(player)) order.Add(player); // the winner
		for (int i = _fallen.Count - 1; i >= 0; i--) order.Add(_fallen[i]); // last to fall first
		foreach (ulong player in present)
			if (!order.Contains(player)) order.Add(player); // had no fighter
		order.RemoveAll(player => !present.Contains(player)); // left the game
		
		if (_fightOver)
		{
			if (_steam.GetLobby("duel_end") == _lastDuel) return; // already decided, EndDuel is about to run
			int slot = _fightSlot[order[0]];
			foreach (var (player, loserSlot) in _fightSlot)
				if (player != order[0]) Remove((player, loserSlot)); // the loser is deleted
			_steam.SetLobby("tower", $"{_steam.MatchSeed()}|{order[0]}|{slot}");
			_steam.SetLobby("duel_end", $"{_lastDuel}");
			return;
		}
		PublishTurn(0, order.ToArray());
		_steam.SetLobby("fight", FightKey("end"));
	}

	// Everyone, right after the fighters spawn
	private void StartFight()
	{
		_moves.Clear();
		_fallen.Clear();
		_endTimer = FightEndDelay;
		Vector3 center = GetNode<Node3D>("FightScenario/StaticBody3D").GlobalPosition;
		foreach (ulong player in _steam.AllMembers())
		{
			if (Fighter(player) is not RigidBody3D rb) continue;
			rb.CanSleep = false;                           // WakeHitModels turns sleeping bodies into statues
			rb.AxisLockAngularX = rb.AxisLockAngularZ = true; // slides without toppling
			rb.PhysicsMaterialOverride.Friction = 0f;      // DriveFighters does the braking
			_active.Add(_modelIds[(player, _fightSlot[player])]);

			// everyone starts looking at the center
			Vector3 inward = center - rb.GlobalPosition;
			float yaw = Mathf.Atan2(-inward.X, -inward.Z);
			_moves[player] = new Move { Yaw = yaw + ModelFront };
			if (player == SteamUser.GetSteamID().m_SteamID) _camYaw = yaw;
		}
		_camPitch = -0.4f;
		_fighting = InArena(MyFighter);
		//_floorSide = (BoxShape3D)GetNode<CollisionShape3D>("FightScenario/StaticBody3D/CollisionShape3D").Shape;
		SetFloor(_floorSide);
	}
	
	private void SetFloor(float side)
	{
		var shape = (BoxShape3D)GetNode<CollisionShape3D>("FightScenario/StaticBody3D/CollisionShape3D").Shape;
		var mesh = (BoxMesh)GetNode<MeshInstance3D>("FightScenario/StaticBody3D/MeshInstance3D").Mesh;
		shape.Size = new Vector3(side, shape.Size.Y, side);
		mesh.Size = new Vector3(side, mesh.Size.Y, side);
	}

	private RigidBody3D Fighter(ulong player) =>
		_fightSlot.TryGetValue(player, out int slot)
		&& _modelIds.TryGetValue((player, slot), out int id)
		&& _bodies.TryGetValue(id, out var rb) ? rb : null;

	private RigidBody3D MyFighter => Fighter(SteamUser.GetSteamID().m_SteamID);

	// The arena's origin is a bit below its floor, so whoever is under it has fallen
	private bool InArena(RigidBody3D rb) =>
		rb != null && rb.GlobalPosition.Y > GetNode<Node3D>("FightScenario").GlobalPosition.Y;

	// Every physics tick during the fight
	private void UpdateFight(bool host, float delta)
	{
		var mine = MyFighter;
		if (InArena(mine) != _fighting)
		{
			_fighting = !_fighting;
			UpdateView();                                  // fell off: watch from SpectCam
		}

		if (_fighting)
		{
			var look = Basis.FromEuler(new Vector3(_camPitch, _camYaw, 0));
			_placeCam.GlobalTransform = new Transform3D(look,
				mine.GlobalPosition + Vector3.Up * FightCamHeight + look.Z * FightCamDistance);
			if (host || _tick % SendEvery == 0) SendMyMove();
		}
		if (host)
		{
			DriveFighters();
			CheckFallen(delta);
			_floorSide = Mathf.MoveToward(_floorSide, 0f, 0.5f * delta);
			SetFloor(_floorSide);
		}
	}

	private void SendMyMove()
	{
		Vector2 i = Input.MouseMode == Input.MouseModeEnum.Captured // settings closed
			? Input.GetVector("move_left", "move_right", "move_forward", "move_back") : Vector2.Zero;
		Vector3 dir = new Basis(Vector3.Up, _camYaw) * new Vector3(i.X, 0, i.Y); // W = where the camera looks

		using var stream = new System.IO.MemoryStream();
		using var w = new System.IO.BinaryWriter(stream);
		w.Write(++_moveSeq);
		w.Write(dir.X); w.Write(dir.Z);
		w.Write(_camYaw + ModelFront);
		w.Flush();
		if (_steam.IsHost()) OnMoveReceived(SteamUser.GetSteamID().m_SteamID, stream.ToArray());
		else _steam.SendMove(stream.ToArray());
	}

	// Host only: remembers where each player wants to go
	private void OnMoveReceived(ulong from, byte[] data)
	{
		if (!fight || data.Length != MoveBytes) return;
		using var r = new System.IO.BinaryReader(new System.IO.MemoryStream(data));
		int seq = r.ReadInt32();
		if (_moves.TryGetValue(from, out var last) && seq <= last.Seq) return; // late packet
		var dir = new Vector2(r.ReadSingle(), r.ReadSingle());
		float yaw = r.ReadSingle();
		if (!dir.IsFinite() || !float.IsFinite(yaw)) return;
		_moves[from] = new Move { Seq = seq, Tick = _tick, Dir = dir.LimitLength(1f), Yaw = yaw };
	}

	// Host only. Uses forces instead of setting the speed, so fighters can really shove each other
	private void DriveFighters()
	{
		foreach (var (player, move) in _moves)
		{
			if (Fighter(player) is not RigidBody3D rb || !InArena(rb)) continue;
			Vector2 dir = _tick - move.Tick > MoveTimeout ? Vector2.Zero : move.Dir; // e.g. the player left

			var wanted = new Vector3(dir.X, 0, dir.Y) * FightSpeed;
			var speed = new Vector3(rb.LinearVelocity.X, 0, rb.LinearVelocity.Z);
			float grip = dir == Vector2.Zero ? FightBrake : FightPush;
			rb.ApplyCentralForce(((wanted - speed) * 10f).LimitLength(grip) * rb.Mass);

			float turn = Mathf.AngleDifference(rb.GlobalRotation.Y, move.Yaw);
			rb.AngularVelocity = Vector3.Up * turn * FightTurn;
		}
	}
}
