using Godot;
using System;
using Steamworks;

public partial class Testscene : Node3D
{
	private SteamManager _steam;
	private GameSession session;
	// Called when the node enters the scene tree for the first time.
	public override void _Ready()
	{
		session = GetNode<GameSession>("/root/GameSession");
		_steam = GetNode<SteamManager>("/root/SteamManager");
		StartGame();
	}
	public void StartGame()
	{
		session.InGame= true;
		_steam._inGame = true;
		_steam.RefreshPlayers();
	}
	
	

	// Called every frame. 'delta' is the elapsed time since the previous frame.
	public override void _Process(double delta)
	{
	}
}
