using Godot;
using System;
using Steamworks;

public partial class StartMenu : Node2D
{
	// Called when the node enters the scene tree for the first time.
	public override void _Ready()
	{
		
		GetNode<Label>("Label").Text = DateTime.Now.ToString("HH:mm\ndd/MM/yyyy");
		GetNode<TextureButton>("Quit").Pressed += OnQuitPressed;
		GetNode<TextureButton>("Settings").Pressed += OnSetPressed;
		GetNode<TextureButton>("Start").Pressed += OnStartPressed;
		GetNode<TextureButton>("Stats").Pressed += OnStatsPressed;

		
		if (!SteamAPI.Init())
		{
			GetNode<Label>("Usr").Text = "apri prima steam \n patastracchiataccio";
			return;
		}
		GetNode<Label>("Usr").Text = SteamFriends.GetPersonaName();
	}
	private void OnQuitPressed()
	{
		GetTree().Quit();
	}
	
	private void OnStatsPressed()
	{
		GetTree().ChangeSceneToFile("res://scenes/startmenu/todo.tscn");
	}
	
	private void OnStartPressed()
	{
		GetTree().ChangeSceneToFile("res://scenes/intra/intra.tscn");
	}
	
	private void OnSetPressed()
	{
		GetTree().ChangeSceneToFile("res://scenes/settings/settings.tscn");
	}
	// Called every frame. 'delta' is the elapsed time since the previous frame.
	public override void _Process(double delta)
	{
	}
}
