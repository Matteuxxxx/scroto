using Godot;
using Steamworks;

public partial class Player : CharacterBody3D
{
	[Export] public float Speed = 5f;
	[Export] public float Sens = 0.003f;
	public bool IsLocal = true;   // later: false for remote players
	public ulong SteamId;
	private Node3D _model;
	private StaticBody3D body;
	private float _norm;
	private float _yrot;
	private Camera3D _cam;
	private float _pitch;
	private GameSession session;
	private SettingsManager s;
	
	
	private Label3D label;
	public override void _Ready()
	{
		label = GetNode<Label3D>("Label3D");
		label.Text = SteamFriends.GetFriendPersonaName(new CSteamID(SteamId));
		s = GetNode<SettingsManager>("/root/SettingsManager");
		session = GetNodeOrNull<GameSession>("/root/GameSession");
		if (session != null)
		{
			LoadPlayerModel();
		}

		_cam = GetNodeOrNull<Camera3D>("CollisionShape3D/Camera3D");
		if (_cam != null)
		{
			_cam.Current = IsLocal;
			if (IsLocal)
			{
				// Nasconde alla camera locale tutto ciò che sta solo sul layer 2
				_cam.SetCullMaskValue(2, false);
			}
		}

		if (IsLocal)
		{
			if (session != null) session.CaptureMouse = true;
			s.UpdateMouse();
		}
	}

	private void SetModelLayer2(Node root)
	{
		if (root == null) return;

		foreach (var node in root.FindChildren("*", "VisualInstance3D", true, false))
		{
			if (node is VisualInstance3D vi)
			{
				// Imposta SOLO il layer 2 (rimuove il layer 1)
				vi.Layers = 1u << 1;
			}
		}
	}

	private void LoadPlayerModel()
	{
		if (session == null || session.ModelPaths == null || session.ModelPaths.Length == 0 || string.IsNullOrEmpty(session.ModelPaths[0])) return;

		var collisionParent = GetNodeOrNull<Node3D>("CollisionShape3D");
		if (collisionParent == null) return;

		string path = session.ModelPaths[0];
		var steam = GetNode<SteamManager>("/root/SteamManager");
		byte[] bytes = steam.GetModel(SteamId, 0, out float scale, out float yrot);
		if (bytes == null) return;                       // no model: keep the capsule
		var doc = new GltfDocument();
		var state = new GltfState();
		if (doc.AppendFromBuffer(bytes, "", state) != Error.Ok) return;
		var model = doc.GenerateScene(state) as Node3D;
		if (model == null) return;

		// remove the previous preview (capsule or old model)
		body?.QueueFree();

		// wrap in `body` so your mouse rotation in _Input works on it too
		body = new StaticBody3D();
		body.AddChild(model);
		collisionParent.AddChild(body); // must be in the tree BEFORE using GlobalTransform
		_model = model;

		// Applica SOLO il layer 2 a tutte le mesh/visual instance del modello caricato
		if (IsLocal) SetModelLayer2(model);

		// merged AABB in the model's own space
		Aabb total = default; bool first = true;
		var inv = model.GlobalTransform.AffineInverse();
		foreach (var n in model.FindChildren("*", "MeshInstance3D", true, false))
		{
			if (n is not MeshInstance3D mi) continue;
			var box = (inv * mi.GlobalTransform) * mi.GetAabb();
			total = first ? box : total.Merge(box);
			first = false;
		}
		if (first || total.Size.Y < 0.0001f) return;

		_norm = session.Norm / total.Size.Y;

		_yrot = yrot;
		model.Scale = Vector3.One * _norm * scale;
		if (model != null) model.Rotation = new Vector3(0, _yrot, 0);
		model.Position = -(model.Basis * total.GetCenter()); // includes scale and rotation
	}

	public override void _UnhandledInput(InputEvent e)
	{
		if (!IsLocal || _cam == null) return;
		if (e is InputEventMouseMotion m)
		{
			RotateY(-m.Relative.X * Sens);                       // body turns left/right
			_pitch = Mathf.Clamp(_pitch - m.Relative.Y * Sens, -1.5f, 1.5f);
			_cam.Rotation = new Vector3(_pitch, 0, 0);           // camera tilts up/down
		}
	}

	public override void _Process(double delta)
	{
		label.Visible = s.ShowPlrUsr;
	}

	public override void _PhysicsProcess(double delta)
	{
		if (!IsLocal) return;
		Vector2 i = Input.GetVector("move_left", "move_right", "move_forward", "move_back");
		Vector3 dir = Transform.Basis * new Vector3(i.X, 0, i.Y);

		Vector3 v = Velocity;
		v.X = dir.X * Speed;
		v.Z = dir.Z * Speed;
		v.Y = IsOnFloor() ? 0 : v.Y - 9.8f * (float)delta;
		Velocity = v;
		MoveAndSlide();
	}
}
