using Godot;
using System;
using Steamworks;

public partial class Lobby : Node2D
{
	private Label _lab;
	private SteamManager _steam;
	private readonly System.Collections.Generic.Dictionary<ulong, Label> _labels = new();
	private GameSession session;
	private CheckButton _vote;                       // everyone votes, the most popular answer wins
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
		_vote = new CheckButton { Position = new Vector2(440, 380), Visible = false };
		_vote.AddThemeFontOverride("font", GD.Load<Font>("res://data/fonts/429-font.otf"));
		_vote.AddThemeFontSizeOverride("font_size", 24);
		foreach (string c in new[] { "font_color", "font_hover_color", "font_pressed_color", "font_hover_pressed_color", "font_focus_color" })
			_vote.AddThemeColorOverride(c, Colors.Black);
		_vote.Toggled += on => _steam.SetMine("vote_double", on ? "1" : "0");
		AddChild(_vote);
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
		_vote.Visible = true;                          // we're in a lobby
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
		if (_vote is not { Visible: true }) return;
		int yes = _steam.Votes("vote_double"), all = _steam.AllMembers().Count;
		string result = _steam.MostWant("vote_double") ? "vince subito" : "sale e basta";
		_vote.Text = $"doppio al 5 piano: {result}\n(si {yes} - no {all - yes})";
	}
}
