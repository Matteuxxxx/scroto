using Godot;
using System;
using Steamworks;

public partial class Lobby : Node2D
{
	private Label _lab;
	private SteamManager _steam;
	private readonly System.Collections.Generic.Dictionary<ulong, Label> _labels = new();
	private GameSession session;
	// Called when the node enters the scene tree for the first time.
	public override void _Ready()
	{
		session = GetNode<GameSession>("/root/GameSession");
		_steam = GetNode<SteamManager>("/root/SteamManager");
		GetNode<Label>("Label").Text = DateTime.Now.ToString("HH:mm\ndd/MM/yyyy");
		if (!SteamAPI.Init())
		{
			GetNode<Label>("Usr").Text = "apri prima steam \n patastracchiataccio";
			return;
		}
		GetNode<TextureButton>("join2").Visible = false;
		GetNode<TextureButton>("start").Visible = false;
		GetNode<Label>("Usr").Text = SteamFriends.GetPersonaName();
		GetNode<TextureButton>("new").Pressed += OnNewPressed;
		GetNode<TextureButton>("start").Pressed += OnStartPressed;
		GetNode<TextureButton>("join").Pressed += OnJoinPressed;
		GetNode<TextureButton>("join2").Pressed += () => _steam.InviteFriends();
		_steam.PlayerJoined += OnPlayerJoin;
		_steam.PlayerLeft += OnPlayerLeft;
	}
	
	private void OnStartPressed()
	{
		if(!session.IsHost) return;
		_steam.StartLoading();
		//SteamMatchmaking.SetLobbyData(_lobbyId, "state", "loading");
		//GetTree().ChangeSceneToFile("res://scenes/test/testscene.tscn");
	}
	
	private void OnPlayerJoin(ulong id, string name)
	{
		var l = new Label { Text = name };
		GetNode<VBoxContainer>("Players").AddChild(l);
		_labels[id] = l;
		if (session.IsHost) GetNode<TextureButton>("start").Visible=true;
	}

	private void OnPlayerLeft(ulong id)
	{
		if (_labels.Remove(id, out var l)) l.QueueFree();
	}
	
	
	private void OnNewPressed()
	{
		_steam.HostLobby(GetNode<LineEdit>("Code").Text);
		session.IsHost = true;
		GetNode<TextureButton>("join").Visible = false;
		GetNode<TextureButton>("new").Visible = false;
		GetNode<TextureButton>("join2").Visible = true;
	}
	
	private void OnJoinPressed()
	{
		session.IsHost = false;
		_steam.JoinByCode(GetNode<LineEdit>("Code").Text);
		GetNode<TextureButton>("join").Visible = false;
		GetNode<TextureButton>("new").Visible = false;
	}
	public override void _ExitTree()
	{
		_steam.PlayerJoined -= OnPlayerJoin;
		_steam.PlayerLeft -= OnPlayerLeft;
	}

	// Called every frame. 'delta' is the elapsed time since the previous frame.
	public override void _Process(double delta)
	{
	}
}
