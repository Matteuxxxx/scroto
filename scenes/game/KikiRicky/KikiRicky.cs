using Godot;
using System;
using Steamworks;
using System.Threading.Tasks;
using System.Collections.Generic;

public partial class KikiRicky : Node3D
{
	
	private SteamManager _steam;
	private GameSession session;
	private bool done = false;
	private bool _loaded = false;                    // this PC has everyone's models
	
	//per turn temp
	private int Dice1 = 0;
	private int Dice2 = 0;
	private bool CanLaunch = false;
	private readonly int[] _steps = new int[3];      // layers each model still has to climb
	

	// Physics sync: only the host simulates, the others copy its results
	private const int EggId = 1000;
	private const int SendEvery = 3;                 // physics ticks between packets (about 20 per second)
	private const int BodyBytes = 32;                // id + position + rotation
	private const int HeaderBytes = 12;              // packet number + slide angle + arena floor side
	private readonly Dictionary<int, RigidBody3D> _bodies = new();       // same id on every client
	private readonly Dictionary<int, Transform3D> _targets = new();      // last state from the host
	private readonly HashSet<int> _active = new();   // host: bodies moved by physics, the others stand still
	private int _seq;                                // packet number, to drop late ones
	private int _tick;

	// Turns: the host decides, everyone reads the same order and turn number
	private ulong[] _order = Array.Empty<ulong>();
	private int _turn = -1;                          // keeps growing, the order loops
	private const ulong EggTimeout = 10000;          // milliseconds after the launch, then the turn ends anyway
	private int _eggTurn = -1;                       // turn of the last launch: one egg per turn
	private ulong _eggTime;                          // when it was launched
	private ulong CurrentPlayer => _turn < 0 ? 0 : _order[_turn % _order.Length];
	private bool IsMyTurn => _turn >= 0 && CurrentPlayer == SteamUser.GetSteamID().m_SteamID;
	private string TurnKey => _steam.MatchSeed() + ":" + _turn; // unique, so old requests never count

	// Slide: the aiming player turns it, the host passes it on to everyone
	private const float SlideSens = 0.003f;
	private AnimatableBody3D _slide;
	private Camera3D _mainCam;
	private Camera3D _slideCam;
	private bool _aiming;                            // true only for the player turning the slide
	private float _yaw;                              // current angle here
	private float _targetYaw;                        // last angle received

	// Placing a model: the player moves it, the host carries it out
	private const float PlaceSpeed = 1.5f;
	private const float PlaceSens = 0.003f;
	private const float LayerTolerance = 0.2f;       // the floors have raised tiles
	private const float Hover = 0.15f;               // held just above the floor, then dropped
	private const float ModelFront = 0f;//Mathf.Pi;       // models look towards +Z, cameras towards -Z
	private const int PlaceBytes = 25;               // packet number + slot + position + angle + drop
	private readonly Dictionary<(ulong owner, int slot), int> _modelIds = new();
	private readonly List<Vector3> _layers = new();  // one point per layer, bottom to top
	private Camera3D _placeCam;
	private float _camYaw;
	private float _camPitch = -0.6f;
	private int _placing = -1;                       // body I'm placing (-1 = none)
	private int _placingSlot;
	private int _placingLayer;
	private bool _nextMove;                          // look for the next model to place
	private bool _confirm;                           // drop key pressed
	private int _held = -1;                          // host: body being placed by anyone
	private int _placeSeq;                           // sent packets
	private int _placeSeen;                          // host: last packet used this turn
	private bool fight = false;                      // true once this PC is in the arena

	private const float TargetSize = 0.8f; // longest side of every model
	// Called when the node enters the scene tree for the first time.
	public override void _Ready()
	{
		session = GetNode<GameSession>("/root/GameSession");
		_steam = GetNode<SteamManager>("/root/SteamManager");
		_steam.BodiesReceived += OnBodiesReceived;
		_steam.SlideReceived += OnSlideReceived;
		_steam.PlaceReceived += OnPlaceReceived;
		_steam.MoveReceived += OnMoveReceived;

		GetNode<Label>("CanvasLayer/keylab").Text = "";
	

		foreach (var n in GetTree().GetNodesInGroup("layer")) _layers.Add(((Marker3D)n).GlobalPosition);
		_layers.Sort((a, b) => a.Y.CompareTo(b.Y));
		if (_layers.Count == 0) GD.PrintErr("no marker in group layer");
		_placeCam = new Camera3D();
		AddChild(_placeCam);

		_slide = GetNode<AnimatableBody3D>("AnimatableBody3D");
		_mainCam = GetNode<Camera3D>("Camera3D");
		_slideCam = GetNodeOrNull<Camera3D>("AnimatableBody3D/LCam")
			?? GetNode<Camera3D>("AnimatableBody3D/Camera3D");
		_yaw = _targetYaw = _slide.Rotation.Y;
		SetAiming(false);
		if (_steam.IsHost()) _steam.SetAimer(0);
		StartGame();
	}

	public override void _ExitTree()
	{
		_steam.BodiesReceived -= OnBodiesReceived;
		_steam.SlideReceived -= OnSlideReceived;
		_steam.PlaceReceived -= OnPlaceReceived;
		_steam.MoveReceived -= OnMoveReceived;
		session.CaptureMouse = false;
	}
	
	private void OnSlideReceived(float yaw) => _targetYaw = yaw;

	// Swaps camera and mouse on this PC only
	private void SetAiming(bool aiming)
	{
		_aiming = aiming;
		UpdateView();
	}

	private void UpdateView()
	{
		bool placing = _placing >= 0;
		var cam = fight && !_fighting ? GetNode<Camera3D>("FightScenario/SpectCam")
			: placing || _fighting ? _placeCam : _aiming ? _slideCam : _mainCam;
		cam.MakeCurrent();
		GetNode<Label>("CanvasLayer/keylab").Text = placing ? "premi spazip per piazzarw" : _aiming && _eggTurn != _turn ? "premi E per lanciarw l'uovp" : "";
		session.CaptureMouse = fight ? _fighting : _aiming || placing;
		GetNode<SettingsManager>("/root/SettingsManager").UpdateMouse();
	}

	public override void _UnhandledInput(InputEvent e)
	{
		// captured = aiming, placing or fighting, and settings closed
		if (Input.MouseMode == Input.MouseModeEnum.Captured && e is InputEventMouseMotion m)
		{
			if (_placing >= 0 || _fighting)
			{
				_camYaw -= m.Relative.X * PlaceSens;
				_camPitch = Mathf.Clamp(_camPitch - m.Relative.Y * PlaceSens, -1.4f, -0.15f);
			}
			else if (_aiming) _yaw -= m.Relative.X * SlideSens;
		}
		if (_placing >= 0 && e is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Space }) _confirm = true;

		// during your turn: E = launch the egg
		if (IsMyTurn && e is InputEventKey { Pressed: true, Echo: false } k)
		{
			if (k.Keycode == Key.E && _aiming) _steam.SetMine("launch", TurnKey); // everyone spawns it in ReadEgg
		}
	}

	private void UpdateSlide(bool host, float weight)
	{
		bool mine = !fight && _steam.Aimer() == SteamUser.GetSteamID().m_SteamID;
		if (mine != _aiming) SetAiming(mine);

		if (_aiming) _targetYaw = _yaw;                   // no lag for whoever is turning it
		else _yaw = Mathf.LerpAngle(_yaw, _targetYaw, weight);
		_slide.Rotation = new Vector3(0, _yaw, 0);        // in the physics step, so it pushes the egg

		if (_aiming && !host && _tick % SendEvery == 0) _steam.SendSlide(_yaw);
	}

	public override void _PhysicsProcess(double delta)
	{
		bool host = _steam.IsHost();
		float weight = 1f - Mathf.Exp(-15f * (float)delta); // smooths the gaps between packets
		_tick++;
		UpdateSlide(host, weight);
		if (_nextMove) StartNextMove();
		if (_placing >= 0) UpdatePlacing((float)delta);
		if (host) HoldTower();
		if (host) WakeHitModels((float)delta);
		foreach (var (id, rb) in _bodies)
		{
			bool freeze = !host || !_active.Contains(id);
			if (rb.Freeze != freeze)
			{
				rb.Freeze = freeze;
				if (!freeze)
				{
					rb.LinearVelocity = rb.AngularVelocity = Vector3.Zero;
					rb.Sleeping = false;
				}
			}
			if ((!host || id == _held) && id != _placing && _targets.TryGetValue(id, out var target))
				rb.GlobalTransform = rb.GlobalTransform.InterpolateWith(target, weight);
		}
		if (fight) UpdateFight(host, (float)delta);
		if (host && _tick % SendEvery == 0) SendBodies();
	}

	// Host only. Models stand still like statues until something is about to hit them.
	// Waking them just BEFORE the impact lets physics give them the full force of it
	private void WakeHitModels(float delta)
	{
		foreach (int id in new List<int>(_active))
		{
			if (!_bodies.TryGetValue(id, out var rb)) continue;
			if (id != EggId && rb.Sleeping) { _active.Remove(id); continue; } // it settled: statue again

			for (int step = 0; step <= 2; step++)            // now, and where it will be in 1 and 2 ticks
			{
				var at = new Transform3D(rb.GlobalBasis, rb.GlobalPosition + rb.LinearVelocity * delta * step);
				foreach (var hit in Touching(rb, at))
					foreach (var (otherId, other) in _bodies)
						if (other == hit) _active.Add(otherId);  // it can wake others in turn, like dominoes
			}
		}
	}

	private void SendBodies()
	{
		using var stream = new System.IO.MemoryStream();
		using var w = new System.IO.BinaryWriter(stream);
		w.Write(++_seq);
		w.Write(_yaw);
		w.Write(_floorSide);
		foreach (var (id, rb) in _bodies)
		{
			Vector3 p = rb.GlobalPosition;
			Quaternion q = rb.GlobalBasis.GetRotationQuaternion();
			w.Write(id);
			w.Write(p.X); w.Write(p.Y); w.Write(p.Z);
			w.Write(q.X); w.Write(q.Y); w.Write(q.Z); w.Write(q.W);
		}
		w.Flush();
		_steam.SendBodies(stream.ToArray());
	}

	private void OnBodiesReceived(byte[] data)
	{
		if (data.Length < HeaderBytes || (data.Length - HeaderBytes) % BodyBytes != 0) return;
		using var r = new System.IO.BinaryReader(new System.IO.MemoryStream(data));
		int seq = r.ReadInt32();
		if (seq <= _seq) return;                            // older than what we already have
		_seq = seq;
		_targetYaw = r.ReadSingle();
		_floorSide = r.ReadSingle();
		if (fight) SetFloor(_floorSide);
		for (int n = (data.Length - HeaderBytes) / BodyBytes; n > 0; n--)
		{
			int id = r.ReadInt32();
			var p = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
			var q = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
			_targets[id] = new Transform3D(new Basis(q.Normalized()), p);
		}
	}
	public void StartGame()
	{
		session.InGame= true;
		Prepare();
	}
	
	private async void Prepare()
	{
		_steam.SetKrReady(false);
		await CheckPlayerModels();
		_steam.SetKrReady(true);
		done = true;
	}
	
	// Returns only when all 3 slots hold a loadable model
	private async Task CheckPlayerModels()
	{
		for (int slot = 0; slot < session.ModelPaths.Length; slot++)
		{
			if (IsValidModel(session.ModelPaths[slot])) continue;

			var mouse = Input.MouseMode;
			Input.MouseMode = Input.MouseModeEnum.Visible;
			string path;
			do path = await AskForModel(slot);
			while (!IsValidModel(path));
			Input.MouseMode = mouse;

			session.ModelPaths[slot] = path;
			_steam.SendModel(slot); // the others need it too
		}
	}

	private static bool IsValidModel(string path)
	{
		if (string.IsNullOrEmpty(path) || !Godot.FileAccess.FileExists(path)) return false;
		var model = ModelUtils.Load(path);
		if (model == null) return false;
		bool ok = ModelUtils.Bounds(model).GetLongestAxisSize() > 0.0001f;
		model.Free();
		return ok;
	}

	private Task<string> AskForModel(int slot)
	{
		var result = new TaskCompletionSource<string>();
		var dialog = new FileDialog
		{
			Title = $"Choose model {slot + 1} of 3",
			FileMode = FileDialog.FileModeEnum.OpenFile,
			Access = FileDialog.AccessEnum.Filesystem,
			Filters = new[] { "*.glb" },
			UseNativeDialog = true
		};
		dialog.FileSelected += p => { dialog.QueueFree(); result.TrySetResult(p); };
		dialog.Canceled += () => { dialog.QueueFree(); result.TrySetResult(""); }; // asks again
		AddChild(dialog);
		dialog.PopupCentered(new Vector2I(800, 500));
		return result.Task;
	}

	// Spawns every player's models. Each client computes the same layout:
	// same seed + same marker order + same player order
	private void SpawnPlayerModels()
	{
		
		string group = fight ? "fightspawn" : "plrspawn";
		var markers = GetTree().GetNodesInGroup(group);
		if (markers.Count == 0) { GD.PrintErr("no marker in group " + group); return; }

		// shuffle the markers like a deck of cards, using the shared seed
		var rng = new System.Random(_steam.MatchSeed());
		for (int i = markers.Count - 1; i > 0; i--)
		{
			int j = rng.Next(i + 1);
			(markers[i], markers[j]) = (markers[j], markers[i]);
		}
		int slots = fight ? 1 : session.ModelPaths.Length; // one fighter per player
		int index = 0;
		foreach (ulong id in _steam.AllMembers())
		{
			for (int slot = 0; slot < slots; slot++)
			{
				var marker = (Marker3D)markers[index % markers.Count];
				int layer = index / markers.Count; // more models than markers: stack them
				int bodyId = index++;              // always advance, so the layout stays the same

				var model = ModelUtils.Load(_steam.GetModel(id, slot, out _, out float yrot));
				if (model == null) { GD.PrintErr($"model {slot} of {id} missing"); continue; }
				_modelIds[(id, slot)] = bodyId;
				SpawnBody(bodyId, model, yrot, marker.GlobalPosition + Vector3.Up * layer * TargetSize * 1.2f, TargetSize);
				// they don't fall by themselves, so stand them on the floor
				if (layer == 0 && _bodies.TryGetValue(bodyId, out var rb) && FloorBelow(marker.GlobalPosition) is float floor)
					rb.GlobalPosition = new Vector3(marker.GlobalPosition.X, floor + BottomOf(rb), marker.GlobalPosition.Z);
			}
		}
	}

	// Centers the model and builds matching hitboxes. size = longest side, null = keep the original size
	private void SpawnBody(int id, Node3D model, float yrot, Vector3 position, float? size)
	{
		Aabb box = ModelUtils.Bounds(model);
		if (box.GetLongestAxisSize() < 0.0001f) { model.Free(); return; }

		float factor = size is float s ? s / box.GetLongestAxisSize() : 1f;
		var basis = new Basis(Vector3.Up, yrot) * Basis.FromScale(Vector3.One * factor);
		model.Transform = new Transform3D(basis, -(basis * box.GetCenter()));

		var rb = new RigidBody3D
		{
			Mass = 1f,
			ContinuousCd = id == EggId,                    // small and fast: must not pass through walls
			FreezeMode = RigidBody3D.FreezeModeEnum.Kinematic,
			Freeze = id != EggId || !_steam.IsHost(),      // the egg must be free from the start
			PhysicsMaterialOverride = new PhysicsMaterial { Friction = 1f }
		};
		if (id == EggId)
		{
			rb.LinearDampMode = rb.AngularDampMode = RigidBody3D.DampMode.Replace;
			rb.LinearDamp = 0f;
			rb.AngularDamp = 0f;
			rb.PhysicsMaterialOverride.Friction = 0.6f;
		}
		rb.AddChild(model);

		foreach (var n in model.FindChildren("*", "MeshInstance3D", true, false))
		{
			var mi = (MeshInstance3D)n;
			var shape = mi.Mesh?.CreateConvexShape();
			if (shape == null) continue;
			// scale, rotation and offset are baked into the points
			shape.Points = (model.Transform * ModelUtils.RelativeTo(mi, model)) * shape.Points;
			rb.AddChild(new CollisionShape3D { Shape = shape });
		}

		rb.Position = position;                            // BEFORE AddChild, or physics starts it at 0,0,0
		GetTree().CurrentScene.AddChild(rb);               // sibling, not a child of the platform

		if (_bodies.Remove(id, out var old)) old.QueueFree(); // e.g. a new egg replaces the last one
		_targets.Remove(id);
		_bodies[id] = rb;
		if (id == EggId) _active.Add(id); else _active.Remove(id);
	}
	
	// TURN

	private void OnMyTurnStart()
	{
		GD.Print("my turn!");
		DiceRoll();
		ShowDice();                                       // then places the models that climb
	}

	// All the models that had to climb are in place
	private void OnMovesDone()
	{
		if (CanLaunch) UseSlide(true);                    // the host ends the turn after the launch
		else EndMyTurn();
	}
	
	private void DiceRoll()
	{
		Dice1 = GD.RandRange(1, 3);
		GD.Print(Dice1.ToString());
		Dice2 = GD.RandRange(1, 6);
		GD.Print(Dice2.ToString());
		CanLaunch = Dice2 >= 4;

		Array.Clear(_steps);
		_steps[Dice1 - 1]++;
		if (Dice2 <= 3) _steps[Dice2 - 1]++;
		GD.Print(string.Join(",", _steps));	
	}

	private void OnMyTurnEnd()
	{
		GD.Print("turn over");
		_nextMove = false;
		CloseDice();
		StopPlacing();
	}

	// Call these during your turn. They are requests: the host carries them out
	private void EndMyTurn() { if (IsMyTurn) _steam.SetMine("turn_done", TurnKey); }
	private void UseSlide(bool on) { if (IsMyTurn) _steam.SetMine("slide", on ? TurnKey : ""); }

	// ---- Placing models ----

	// Picks the next model with steps left and puts it on its new layer
	private void StartNextMove()
	{
		_nextMove = false;
		ulong me = SteamUser.GetSteamID().m_SteamID;
		for (int slot = 0; slot < _steps.Length; slot++)
		{
			
			int steps = _steps[slot];
			_steps[slot] = 0;
			if (steps == 0 || !_modelIds.TryGetValue((me, slot), out int id)) continue;
			if (!_bodies.TryGetValue(id, out var rb)) continue;

			if (TowerHolder() == (me, slot)) { AskClimb(slot, steps); continue; } // already on the tower: wins

			int from = LayerOf(rb);
			int to = Math.Min(from + steps, _layers.Count - 1);
			if (to <= from) { AskClimb(slot, steps); continue; } // on the last layer: goes on the tower

			_placing = id;
			_placingSlot = slot;
			_placingLayer = to;
			_confirm = false;
			rb.GlobalTransform = new Transform3D(Basis.Identity, _layers[to] + Vector3.Up * (BottomOf(rb) + Hover));
			Vector3 inward = _layers[^1] - _layers[to];      // start looking towards the tower
			if (new Vector2(inward.X, inward.Z).Length() > 0.1f) _camYaw = Mathf.Atan2(-inward.X, -inward.Z);
			UpdateView();
			return;
		}
		OnMovesDone();
	}

	private void UpdatePlacing(float delta)
	{
		var rb = _bodies[_placing];
		if (Input.MouseMode == Input.MouseModeEnum.Captured)
		{
			Vector2 i = Input.GetVector("move_left", "move_right", "move_forward", "move_back");
			Vector3 move = new Basis(Vector3.Up, _camYaw) * new Vector3(i.X, 0, i.Y) * PlaceSpeed * delta;
			// blocked? try one axis at a time, to glide along the edge
			if (!TryMove(rb, move) && !TryMove(rb, new Vector3(move.X, 0, 0))) TryMove(rb, new Vector3(0, 0, move.Z));
		}

		rb.GlobalBasis = new Basis(Vector3.Up, _camYaw + ModelFront); // faces where the camera looks

		var look = Basis.FromEuler(new Vector3(_camPitch, _camYaw, 0));
		_placeCam.GlobalTransform = new Transform3D(look, rb.GlobalPosition + look.Z * 2f);

		bool drop = _confirm && IsFree(rb);
		if (_confirm && !drop) GD.Print("another model is in the way");
		_confirm = false;
		if (drop) Settle(rb);
		if (drop || _tick % SendEvery == 0) SendPlace(rb.GlobalPosition, _camYaw + ModelFront, drop);
		if (!drop) return;
		_targets[_placing] = rb.GlobalTransform;
		StopPlacing();
		_nextMove = true;
	}

	// Lowers the model to the floor, or onto the raised tiles if it stands on some
	private void Settle(RigidBody3D rb)
	{
		Vector3 floor = rb.GlobalPosition + Vector3.Down * Hover;
		for (float up = 0.01f; up <= Hover; up += 0.01f)
		{
			rb.GlobalPosition = floor + Vector3.Up * up;
			if (!TouchesMap(rb)) return;
		}
		rb.GlobalPosition = floor;                        // it leans on a wall: just use the floor
	}

	private void StopPlacing()
	{
		if (_placing < 0) return;
		_placing = -1;
		UpdateView();
	}

	private bool TryMove(RigidBody3D rb, Vector3 move)
	{
		Vector3 next = rb.GlobalPosition + move;
		float layer = _layers[_placingLayer].Y;
		if (FloorBelow(new Vector3(next.X, layer + 1.5f, next.Z)) is not float floor) return false;
		if (Mathf.Abs(floor - layer) > LayerTolerance) return false; // edge or wall
		next.Y = floor + BottomOf(rb) + Hover;
		rb.GlobalPosition = next;
		return true;
	}

	// Height of the map under a point, ignoring models and egg
	private float? FloorBelow(Vector3 from)
	{
		var query = PhysicsRayQueryParameters3D.Create(from, from + Vector3.Down * 10f);
		var ignore = new Godot.Collections.Array<Rid>();
		foreach (var rb in _bodies.Values) ignore.Add(rb.GetRid());
		query.Exclude = ignore;
		var hit = GetWorld3D().DirectSpaceState.IntersectRay(query);
		return hit.Count == 0 ? null : hit["position"].AsVector3().Y;
	}

	// Read from the real height, so it's right even after a fall
	private int LayerOf(RigidBody3D rb)
	{
		float floor = FloorBelow(rb.GlobalPosition) ?? float.MinValue;
		int layer = 0;
		for (int i = 1; i < _layers.Count; i++)
			if (floor > _layers[i].Y - LayerTolerance) layer = i;
		return layer;
	}

	// Distance from the model's center to its lowest point when upright
	private static float BottomOf(RigidBody3D rb)
	{
		float min = 0f;
		foreach (var c in rb.GetChildren())
			if (c is CollisionShape3D { Shape: ConvexPolygonShape3D shape })
				foreach (Vector3 p in shape.Points) min = Mathf.Min(min, p.Y);
		return -min;
	}

	// True if no other model or egg overlaps this one
	private bool IsFree(RigidBody3D rb) => Touching(rb, rb.GlobalTransform).Count == 0;

	// Models and egg that this body would touch if it was at that spot
	private List<RigidBody3D> Touching(RigidBody3D rb, Transform3D at)
	{
		var found = new List<RigidBody3D>();
		foreach (var c in Overlaps(rb, at))
			if (c is RigidBody3D other) found.Add(other);
		return found;
	}

	private bool TouchesMap(RigidBody3D rb)
	{
		foreach (var c in Overlaps(rb, rb.GlobalTransform))
			if (c is not RigidBody3D) return true;
		return false;
	}

	private List<GodotObject> Overlaps(RigidBody3D rb, Transform3D at)
	{
		var found = new List<GodotObject>();
		foreach (var c in rb.GetChildren())
		{
			if (c is not CollisionShape3D cs) continue;
			var query = new PhysicsShapeQueryParameters3D
			{
				Shape = cs.Shape,
				Transform = at,
				Exclude = new Godot.Collections.Array<Rid> { rb.GetRid() }
			};
			foreach (var hit in GetWorld3D().DirectSpaceState.IntersectShape(query))
				found.Add(hit["collider"].AsGodotObject());
		}
		return found;
	}

	private void SendPlace(Vector3 p, float yaw, bool drop)
	{
		using var stream = new System.IO.MemoryStream();
		using var w = new System.IO.BinaryWriter(stream);
		w.Write(++_placeSeq);
		w.Write(_placingSlot);
		w.Write(p.X); w.Write(p.Y); w.Write(p.Z);
		w.Write(yaw);
		w.Write(drop);
		w.Flush();
		if (_steam.IsHost()) OnPlaceReceived(SteamUser.GetSteamID().m_SteamID, stream.ToArray());
		else _steam.SendPlace(stream.ToArray(), drop);
	}

	// Host only: holds the model where the player wants it, or drops it there
	private void OnPlaceReceived(ulong from, byte[] data)
	{
		if (fight || _turn < 0 || from != CurrentPlayer || data.Length != PlaceBytes) return;
		using var r = new System.IO.BinaryReader(new System.IO.MemoryStream(data));
		int seq = r.ReadInt32();
		if (seq <= _placeSeen) return;                    // late packet
		_placeSeen = seq;
		int slot = r.ReadInt32();
		var p = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
		float yaw = r.ReadSingle();
		bool drop = r.ReadBoolean();
		if (!p.IsFinite() || !float.IsFinite(yaw) || !_modelIds.TryGetValue((from, slot), out int id)) return; // only their own models
		if (!_bodies.TryGetValue(id, out var rb)) return;

		if (_held != id)
		{
			Release();
			_held = id;
			_active.Remove(id);                            // back to being a statue
			rb.CollisionLayer = rb.CollisionMask = 0;      // must not push the others while it moves
		}
		_targets[id] = new Transform3D(new Basis(Vector3.Up, yaw), p);
		if (!drop) return;
		rb.GlobalTransform = _targets[id];
		Release();
	}

	// Host only: lets go of the held model, which stands still until something hits it
	private void Release()
	{
		if (_held < 0) return;
		var rb = _bodies[_held];
		_held = -1;
		rb.CollisionLayer = rb.CollisionMask = 1;
	}

	// ---- Turn system ----

	// Seed, turn and order travel together, e.g. "1234|5|idA,idB,idC"
	private void PublishTurn(int turn, ulong[] order) =>
		_steam.SetLobby("turns", $"{_steam.MatchSeed()}|{turn}|{string.Join(",", order)}");

	// Everyone: notices when the turn changes
	private void ReadTurn()
	{
		string[] parts = _steam.GetLobby("turns").Split('|');
		if (parts.Length != 3 || parts[0] != _steam.MatchSeed().ToString()) return; // not started, or an old match
		int turn = int.Parse(parts[1]);
		if (turn == _turn) return;

		if (IsMyTurn) OnMyTurnEnd();
		Release();                                        // e.g. the player left while placing
		_placeSeen = 0;
		_order = Array.ConvertAll(parts[2].Split(','), ulong.Parse);
		_turn = turn;
		if (IsMyTurn) OnMyTurnStart();
	}

	// Host only: carries out the current player's requests
	private void RunTurn()
	{
		var present = _steam.AllMembers();
		bool here = present.Contains(CurrentPlayer);

		ulong aimer = here && _steam.GetOf(CurrentPlayer, "slide") == TurnKey ? CurrentPlayer : 0;
		if (aimer != _steam.Aimer()) _steam.SetAimer(aimer);

		if (here && RunTower(present)) return;            // a duel or a win: the turn can't end now
		if (here && _held >= 0) return;                   // the final position hasn't arrived yet
		if (here && _steam.GetOf(CurrentPlayer, "turn_done") != TurnKey && !EggDone()) return;
		for (int i = 1; i <= _order.Length; i++)           // next in the row, skipping who left
		{
			if (!present.Contains(_order[(_turn + i) % _order.Length])) continue;
			PublishTurn(_turn + i, _order);
			return;
		}
	}
	
	// Everyone: spawns the egg when the current player launches it, once per turn
	private void ReadEgg()
	{
		if (_turn < 0 || _eggTurn == _turn || _steam.GetOf(CurrentPlayer, "launch") != TurnKey) return;
		_eggTurn = _turn;
		_eggTime = Time.GetTicksMsec();
		SpawnEgg("res://data/models/KR_eg.glb");
		UpdateView();                                     // hides the launch hint
	}

	// Host only: the egg was launched this turn, and nothing is moving anymore
	private bool EggDone()
	{
		if (_eggTurn != _turn) return false;
		if (Time.GetTicksMsec() - _eggTime > EggTimeout) return true;
		foreach (int id in _active)
			if (_bodies.TryGetValue(id, out var rb) && !rb.Sleeping) return false;
		return true;
	}

	public void SpawnEgg(string glbPath)
	{
		//var model = ModelUtils.Load(glbPath);
		//if (model == null) { GD.PrintErr("glb load failed: " + glbPath); return; }
		var scene = GD.Load<PackedScene>(glbPath);
		if (scene == null) { GD.PrintErr("glb load failed: " + glbPath); return; }
		var model = scene.Instantiate<Node3D>();
		var marker = GetTree().GetFirstNodeInGroup("objspawn") as Marker3D;
		SpawnBody(EggId, model, 0f, marker.GlobalPosition, null); // must fit in the tower
	}

	// Called every frame. 'delta' is the elapsed time since the previous frame.
	public override void _Process(double delta)
	{
		// every client waits until it has everyone's models
		if (done && !_loaded && _steam.EveryoneReady("kr_ready") && _steam.AllModelsReceived())
		{
			_loaded = true;
			_steam.SetMine("fight_ready", _steam.MatchSeed().ToString());
		}

		if (!_loaded) return;
		ReadFight();
		if (!_fightOver) return;                          // the fight decides the turn order
		ReadTower();
		ReadDuel();
		if (_gameOver) return;
		if (fight) return;
		ReadTurn();
		ReadEgg();
		if (_steam.IsHost() && _turn >= 0) RunTurn();
	}
}
