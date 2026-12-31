using Godot;
using System;

public partial class Todo : Node2D
{
	// Called when the node enters the scene tree for the first time.
	public override void _Ready()
	{
		GetNode<TextureButton>("Back").Pressed += () => GetTree().ChangeSceneToFile("res://scenes/startmenu/start_menu.tscn");
		GetNode<TextureButton>("Back2").Pressed += () => {Error err = OS.ShellOpen("https://github.com/Matteuxxxx/scroto/issues/new"); if (err != Error.Ok)
		{
			GD.PrintErr($"Failed to open URL: {err}");
		}
		};
	}

	// Called every frame. 'delta' is the elapsed time since the previous frame.
	public override void _Process(double delta)
	{
	}
}
