using Godot;
using Steamworks;
using System.Collections.Generic;

// The tower: a model rolled on the last layer climbs on top, and wins if it's rolled again.
// The current player asks, the host decides and writes the result in the lobby, everyone reads it
public partial class KikiRicky
{
	private readonly HashSet<string> _climbSeen = new(); // host: requests already carried out
	private (ulong owner, int slot) _towerModel;     // host: the model the height below belongs to
	private float _towerFeet;                        // host: its height above the marker
	private bool _gameOver;
	private string _lastDuel;

	// ---- Current player ----

	// steps = how many times this model was rolled this turn (1 or 2)
	private void AskClimb(int slot, int steps) => _steam.SetMine("climb" + slot, TurnKey + ":" + steps);

	// ---- Everyone ----

	// Who is on the tower. owner 0 = nobody
	private (ulong owner, int slot) TowerHolder()
	{
		string[] parts = _steam.GetLobby("tower").Split('|'); // seed|owner|slot
		return parts.Length == 3 && parts[0] == _steam.MatchSeed().ToString()
			? (ulong.Parse(parts[1]), int.Parse(parts[2])) : (0, 0);
	}

	// Every frame: deletes the models the host removed, and shows the winner
	private void ReadTower()
	{
		string[] removed = _steam.GetLobby("removed").Split('|'); // seed|owner:slot|owner:slot...
		if (removed[0] == _steam.MatchSeed().ToString())
			for (int i = 1; i < removed.Length; i++)
			{
				string[] who = removed[i].Split(':');
				DeleteModel((ulong.Parse(who[0]), int.Parse(who[1])));
			}

		string[] winner = _steam.GetLobby("winner").Split('|');   // seed|owner
		if (!_gameOver && winner.Length == 2 && winner[0] == _steam.MatchSeed().ToString())
			ShowWinner(ulong.Parse(winner[1]));
	}
	
	private void ReadDuel()
	{
		if (fight && _steam.GetLobby("duel_end") == _lastDuel) EndDuel();
		string[] parts = _steam.GetLobby("duel").Split('|');
		if (parts.Length != 6 || parts[0] != _steam.MatchSeed().ToString() || _steam.GetLobby("duel") == _lastDuel) return;
		_lastDuel = _steam.GetLobby("duel");
		
		StartDuel((ulong.Parse(parts[2]), int.Parse(parts[3])), (ulong.Parse(parts[4]), int.Parse(parts[5])));
	}
	
	private void StartDuel((ulong owner, int slot) attacker, (ulong owner, int slot) holder)
	{
		GD.Print("duel");
		StopPlacing();
		Release();                                        // or the host would wait forever for its final position
		_nextMove = false;
		CloseDice();
		fight = true;
		_fightSlot.Clear();
		_fightSlot[attacker.owner] = attacker.slot;
		_fightSlot[holder.owner] = holder.slot;

		var markers = GetTree().GetNodesInGroup("fightspawn");
		PlaceFighter(attacker.owner, (Marker3D)markers[0]);
		PlaceFighter(holder.owner, (Marker3D)markers[1]);
		
		_floorSide = 16f;
		StartFight();
		SetAiming(false);
	}

	private void EndDuel()
	{
		fight = _fighting = false;
		foreach(ulong player in _fightSlot.Keys)
		{
			//Fighter(player);
			if (Fighter(player) is not RigidBody3D rb) continue;
			rb.CanSleep = true;                           // WakeHitModels turns sleeping bodies into statues
			rb.AxisLockAngularX = rb.AxisLockAngularZ = false; // slides without toppling
			rb.PhysicsMaterialOverride.Friction = 1f;
			rb.CollisionLayer = rb.CollisionMask = 1;
			_active.Remove(_modelIds[(player, _fightSlot[player])]); 
			
		}
		SetAiming(false);
		if (IsMyTurn) _nextMove = true;
	}
	// Moves a player's fighter from the pyramid to the arena
	private void PlaceFighter(ulong owner, Marker3D marker)
	{
		var rb = Fighter(owner);
		if (rb == null) return;
		rb.CollisionLayer = rb.CollisionMask = 1;         // the one on the tower had none
		rb.GlobalTransform = new Transform3D(Basis.Identity, marker.GlobalPosition); // upright
		_targets.Remove(_modelIds[(owner, _fightSlot[owner])]); // forget its old place on the pyramid
	}

	private void DeleteModel((ulong owner, int slot) model)
	{
		if (!_modelIds.Remove(model, out int id)) return; // already deleted
		_targets.Remove(id);
		_active.Remove(id);
		if (_bodies.Remove(id, out var rb)) rb.QueueFree();
	}

	private void ShowWinner(ulong id)
	{
		_gameOver = true;
		_nextMove = false;
		CloseDice();
		StopPlacing();

		var ui = new CanvasLayer { Layer = 3 };
		AddChild(ui);
		var label = new Label
		{
			Text = "vince " + SteamFriends.GetFriendPersonaName(new CSteamID(id)) + "!",
			HorizontalAlignment = HorizontalAlignment.Center,
			VerticalAlignment = VerticalAlignment.Center,
			MouseFilter = Control.MouseFilterEnum.Ignore
		};
		label.AddThemeFontSizeOverride("font_size", 72);
		label.AddThemeConstantOverride("outline_size", 16);
		label.AddThemeColorOverride("font_outline_color", Colors.Black);
		label.SetAnchorsPreset(Control.LayoutPreset.FullRect);
		ui.AddChild(label);
	}

	// ---- Host only ----

	// Carries out the current player's climbs. True = a duel or a win, so the turn must not end now
	private bool RunTower(List<ulong> present)
	{
		for (int slot = 0; slot < _steps.Length; slot++)
		{
			string ask = _steam.GetOf(CurrentPlayer, "climb" + slot);
			if (!ask.StartsWith(TurnKey + ":")) continue;     // from an older turn
			if (!_climbSeen.Add(slot + "/" + ask)) continue;  // it stays readable all turn: do it only once

			var model = (CurrentPlayer, slot);
			var holder = TowerHolder();
			if (holder == model) { Win(CurrentPlayer); return true; } // rolled again while on the tower

			if (!_modelIds.TryGetValue(model, out int id) || !_bodies.TryGetValue(id, out var rb)) continue;
			if (LayerOf(rb) != _layers.Count - 1) continue;   // not really on the last layer

			if (holder.owner != 0 && holder.owner != CurrentPlayer && present.Contains(holder.owner))
			{
				GD.Print("duel for the tower!");  
				_steam.SetLobby("duel", $"{_steam.MatchSeed()}|{_turn}|{CurrentPlayer}|{slot}|{holder.owner}|{holder.slot}");
				return true;
			}
			if (holder.owner != 0) Remove(holder);            // my other model, or one of a player who left
			_steam.SetLobby("tower", $"{_steam.MatchSeed()}|{CurrentPlayer}|{slot}");

			// rolled by both dice: the lobby vote decides
			if (ask.EndsWith(":2") && _steam.GetLobby("double_wins") == "1") { Win(CurrentPlayer); return true; }
		}
		return false;
	}

	private void Remove((ulong owner, int slot) model)
	{
		string seed = _steam.MatchSeed().ToString();
		string list = _steam.GetLobby("removed");
		if (!list.StartsWith(seed + "|")) list = seed;    // empty, or from an old match
		_steam.SetLobby("removed", $"{list}|{model.owner}:{model.slot}");
	}

	private void Win(ulong player)
	{
		_steam.SetLobby("winner", $"{_steam.MatchSeed()}|{player}");
		_steam.SetAimer(0);
	}

	// Every physics tick: keeps the model on top while the tower turns. No physics, so it can't fall
	private void HoldTower()
	{
		if (fight) return;
		var model = TowerHolder();
		if (model.owner == 0 || !_modelIds.TryGetValue(model, out int id) || !_bodies.TryGetValue(id, out var rb)) return;

		var marker = (Marker3D)GetTree().GetFirstNodeInGroup("objspawn"); // turns with the tower
		if (_towerModel != model)
		{
			_towerModel = model;
			float roof = FloorBelow(marker.GlobalPosition) ?? marker.GlobalPosition.Y;
			_towerFeet = roof + BottomOf(rb) - marker.GlobalPosition.Y;
		}
		_active.Remove(id);                               // a statue
		rb.CollisionLayer = rb.CollisionMask = 0;         // the egg goes through it
		rb.GlobalTransform = new Transform3D(new Basis(Vector3.Up, _yaw), marker.GlobalPosition + Vector3.Up * _towerFeet);
	}
}
