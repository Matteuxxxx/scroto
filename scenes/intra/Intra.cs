using Godot;
using System;
using Steamworks;

public partial class Intra : Node2D
{
	private StaticBody3D body;
	bool ready = false;
	private Node3D _model;
	private float _norm = 1f;
	private GameSession session;
	private bool _drag;
	private int Model = 0;

	// Called when the node enters the scene tree for the first time.
	public override void _Ready()
	{
		session = GetNode<GameSession>("/root/GameSession");
		session.ModelPaths ??= new string[3];
		session.ModelScales ??= new float[3] { 1f, 1f, 1f };
		session.YRots ??= new float[3];

		GetNode<Label>("Label").Text = DateTime.Now.ToString("HH:mm\ndd/MM/yyyy");
		if (!SteamAPI.Init())
		{
			GetNode<Label>("Usr").Text = "apri prima steam \n patastracchiataccio";
			return;
		}
		GetNode<Label>("Usr").Text = SteamFriends.GetPersonaName();
		GetNode<TextureButton>("caps").Pressed += OnCapsPressed;
		GetNode<TextureButton>("load2").Pressed += OnStartPressed;
		GetNode<TextureButton>("load").Pressed += () => GetNode<FileDialog>("FileDialog").PopupCentered();
		GetNode<FileDialog>("FileDialog").FileSelected += OnFileSelected;
		GetNode<VSlider>("VSlider").ValueChanged += v =>
		{
			int slot = Mathf.Clamp(Model - 1, 0, 2);
			session.ModelScales[slot] = (float)v;
			if (IsInstanceValid(_model))
			{
				Vector3 center = -_model.Position / _model.Scale;
				_model.Scale = Vector3.One * _norm * (float)v;
				_model.Position = -center * _model.Scale; // stay centered
			}
		};
		GetNode<HSlider>("HSlider").ValueChanged += h =>
		{
			int slot = Mathf.Clamp(Model - 1, 0, 2);
			session.YRots[slot] = Mathf.DegToRad((float)h);
			ApplyRot();
		};
	}

	private void ApplyRot()
	{
		int slot = Mathf.Clamp(Model - 1, 0, 2);
		if (body != null) body.Rotation = new Vector3(0, session.YRots[slot], 0);
	}

	private void OnFileSelected(string path)
	{
		if (Model >= 3) return;
		int slot = Model;

		var doc = new GltfDocument();
		var state = new GltfState();
		if (doc.AppendFromFile(path, state) != Error.Ok) return;
		var model = doc.GenerateScene(state) as Node3D;
		if (model == null) return;

		// remove the previous preview (capsule or old model)
		body?.QueueFree();

		// wrap in `body` so your mouse rotation in _Input works on it too
		body = new StaticBody3D();
		body.AddChild(model);
		GetNode<Node3D>("SubViewportContainer/SubViewport/Node3D").AddChild(body);
		ApplyRot();
		_model = model;

		// merged AABB in the model's own space
		Aabb total = default; bool first = true;
		var inv = model.GlobalTransform.AffineInverse();
		foreach (var n in model.FindChildren("*", "MeshInstance3D", true, false))
		{
			var mi = (MeshInstance3D)n;
			var box = (inv * mi.GlobalTransform) * mi.GetAabb();
			total = first ? box : total.Merge(box);
			first = false;
		}
		if (first || total.Size.Y < 0.0001f) return; // no meshes / flat
		_norm = 1.8f / total.Size.Y;                  // normalize to 1.8 m tall
		model.Scale = Vector3.One * _norm * session.ModelScales[slot];
		// move the model's center to the body's origin (so it rotates around its middle)
		model.Position = -total.GetCenter() * model.Scale;
		session.ModelPaths[slot] = path;
		Model++; // only after a successful load
		if (Model == 3)
		{
			ready = true;
		}
	}

	private void OnStartPressed()
	{
		GetTree().ChangeSceneToFile("res://scenes/lobby/lobby.tscn");
	}

	public override void _Input(InputEvent @event)
	{
		if (@event is InputEventMouseButton { ButtonIndex: MouseButton.Left } b)
			_drag = b.Pressed &&
				GetNode<Control>("SubViewportContainer").GetGlobalRect().HasPoint(b.Position);

		if (_drag && @event is InputEventMouseMotion m)
		{
			var s = GetNode<HSlider>("HSlider");
			s.Value = Mathf.PosMod(s.Value + m.Relative.X * 0.5, 360); // triggers ValueChanged
		}
	}

	private void OnCapsPressed() //da sistemare
	{
		if (Model >= 3) return;
		
		int slot = Model;
		body?.QueueFree();
		ready = true;
		body = new StaticBody3D();

		body.AddChild(new CollisionShape3D
		{
			Shape = new CapsuleShape3D { Radius = 0.5f, Height = 2.0f }
		});

		body.AddChild(new MeshInstance3D
		{
			Mesh = new CapsuleMesh { Radius = 0.5f, Height = 2.0f }
		});

		GetNode<Node3D>("SubViewportContainer/SubViewport/Node3D").AddChild(body);
		ApplyRot();
		//session.ModelPaths[slot] = "res://data/models/capsule.glb";
		//GD.Print(session.ModelPaths[slot]);
		//Model++;
	}

	// Called every frame. 'delta' is the elapsed time since the previous frame.
	public override void _Process(double delta)
	{
		if (!ready)
		{
			GetNode<TextureButton>("load2").Visible = false;
		}
		else
		{
			GetNode<TextureButton>("load2").Visible = true;
		}
		GetNode<Label>("Label2").Text = Model.ToString();
	}
}
