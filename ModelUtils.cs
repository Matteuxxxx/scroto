using Godot;

public static class ModelUtils
{
	public static Node3D Load(string path)
	{
		var doc = new GltfDocument();
		var state = new GltfState();
		if (doc.AppendFromFile(path, state) != Error.Ok) return null;
		return doc.GenerateScene(state) as Node3D;
	}

	public static Node3D Load(byte[] bytes)
	{
		if (bytes == null) return null;
		var doc = new GltfDocument();
		var state = new GltfState();
		if (doc.AppendFromBuffer(bytes, "", state) != Error.Ok) return null;
		return doc.GenerateScene(state) as Node3D;
	}

	// Transform of a child compared to the model's root
	public static Transform3D RelativeTo(Node3D node, Node root)
	{
		var t = node.Transform;
		for (var p = node.GetParent(); p != null && p != root; p = p.GetParent())
			if (p is Node3D n) t = n.Transform * t;
		return t;
	}

	public static Aabb Bounds(Node3D model)
	{
		Aabb total = default;
		bool first = true;
		foreach (var n in model.FindChildren("*", "MeshInstance3D", true, false))
		{
			var mi = (MeshInstance3D)n;
			var box = RelativeTo(mi, model) * mi.GetAabb();
			total = first ? box : total.Merge(box);
			first = false;
		}
		return total;
	}
}
