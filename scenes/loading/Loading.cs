using Godot;
using System;

public partial class Loading : Control
{
	private SteamManager _steam;
	public override void _Ready()
	{
		_steam = GetNode<SteamManager>("/root/SteamManager");
		GetNode<Label>("Label").Visible=false;
	}
	public override void _Process(double delta)
	{
		GetNode<ProgressBar>("ProgressBar").Value = _steam.Progress() * 100;
		if (GetNode<ProgressBar>("ProgressBar").Value == 100) GetNode<Label>("Label").Visible=true;
		else GetNode<Label>("Label").Visible=false;
	}
		
}
