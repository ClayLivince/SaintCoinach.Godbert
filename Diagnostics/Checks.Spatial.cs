using Godbert.Workspace;

namespace Godbert.Diagnostics;

sealed partial class Checks
{
    async Task CheckSpatial()
    {
        using var sample = new Session(
            root,
            Environment.GetCommandLineArgs().Last(),
            Language.ChineseSimplified
        );
        // Isolate emitter geometry from camera orientation and texture availability.
        static byte[] Block(string name, params byte[][] fields)
        {
            var payload = fields.SelectMany(x => x).ToArray();
            return
            [
                .. System.Text.Encoding.ASCII.GetBytes(
                    new string(name.Reverse().ToArray()).PadRight(4, '\0')
                ),
                .. BitConverter.GetBytes(payload.Length),
                .. payload,
                .. new byte[(-payload.Length) & 3],
            ];
        }
        static byte[] Number(string name, int value) => Block(name, BitConverter.GetBytes(value));
        static byte[] Curve(string name, float value) =>
            Block(name, Block("Keys", new byte[12], BitConverter.GetBytes(value)));
        Require(
            EffectTimeline.Length(1, 3, .5f) == 3.5f && EffectTimeline.Length(4, 2, 0) == 4,
            "Effect tail and preroll"
        );
        {
            var raw = Block(
                "AVFX",
                Block("Schd", Block("Item", Number("TlNo", 0))),
                Block("TmLn", Block("Item", Number("EmNo", 0), Number("EdTm", 12))),
                Block("Emit", Curve("CrI", 12), Block("ItPr", Number("TgtB", 0))),
                Block(
                    "Ptcl",
                    Number("PrVT", 3),
                    Number("bSCt", 1),
                    Number("LpSt", 2),
                    Number("LpEd", 6),
                    Block(
                        "Smpl",
                        Number("CCnt", 4),
                        Number("CrI", 2),
                        Number("CrIC", 1),
                        Number("CrIL", 20),
                        Number("UvCU", 4),
                        Number("UvCV", 2),
                        Number("UvIv", 2),
                        Number("VMin", BitConverter.SingleToInt32Bits(.1f)),
                        Number("VMax", BitConverter.SingleToInt32Bits(.2f))
                    )
                )
            );
            var pool = new Effect(sample.Packs, raw, token, 60);
            float[] AtFrame(int frame)
            {
                pool.Build(frame / 60f, System.Numerics.Matrix4x4.Identity);
                return pool.Stream[..pool.Used].ToArray();
            }
            var first = AtFrame(3);
            Require(
                first.Length == 120
                    && AtFrame(16).Length == 240
                    && AtFrame(3).SequenceEqual(first)
                    && AtFrame(67).Length == 0,
                "Simple emission, looping and deterministic seek"
            );
            Require(
                first[6] == .25f
                    && first[7] == 0
                    && first[26] == .5f
                    && first[27] == .5f
                    && first[66] == 0
                    && AtFrame(8)[7] == .5f,
                "Each particle animates its own atlas cell"
            );
            Log("Simple particle pool and UV atlas OK");
        }
        foreach (int kind in new[] { 0, 1, 2 })
        {
            byte[] Key(int frame, int type, float value) =>
                [
                    .. BitConverter.GetBytes((short)frame),
                    .. BitConverter.GetBytes((short)type),
                    .. new byte[8],
                    .. BitConverter.GetBytes(value),
                ];
            var fx = new Effect(
                sample.Packs,
                Block(
                    "AVFX",
                    Block("Schd", Block("Item", Number("TlNo", 0))),
                    Block("TmLn", Block("Item", Number("EmNo", 0), Number("EdTm", 30))),
                    Block("Emit", Block("ItPr", Number("TgtB", 0))),
                    Block(
                        "Ptcl",
                        Number("PrVT", 9),
                        Block(
                            "Pos",
                            Block("X", Number("BvPo", 2), Block("Keys", Key(0, 1, 0), Key(8, kind, 8)))
                        )
                    )
                ),
                token
            );
            float X(int frame)
            {
                fx.Build(frame / 60f, System.Numerics.Matrix4x4.Identity);
                return fx.Stream[0];
            }
            float expected = kind switch
            {
                0 => 1.25f,
                1 => 2f,
                _ => 0,
            };
            Require(
                Math.Abs(X(10) - 8 - expected) < .0001f && X(8) == 8 && Math.Abs(X(2) - expected) < .0001f,
                "Key interpolation and additive loop"
            );
            Log($"Curve {kind} OK");
        }
        foreach (int basis in new[] { 2, 4, 5, 6, 9 })
        {
            var bytes = Block(
                "AVFX",
                Block("Schd", Block("Item", Number("TlNo", 0))),
                Block("TmLn", Block("Item", Number("EmNo", 0), Number("EdTm", 30), Number("BdNo", 0))),
                Block("Bind", Block("PrpS", Block("Pos", Curve("Y", 2)))),
                Block("Emit", Block("Rot", Curve("Y", .7f)), Block("ItPr", Number("TgtB", 0))),
                Block("Ptcl", Number("PrVT", 9), Number("RBDT", basis), Block("Data", Curve("Cnt", 4)))
            );
            var fx = new Effect(sample.Packs, bytes, token);
            var placement = new EffectPlacement(
                System.Numerics.Vector3.One,
                default,
                new(3, 0, 1),
                System.Numerics.Vector4.One,
                default,
                default
            );
            var camera = System.Numerics.Matrix4x4.CreateFromYawPitchRoll(.9f, .65f, 0);
            fx.Build(.1f, camera, placement);
            System.Numerics.Vector3 Vertex(int i) => new(fx.Stream[i], fx.Stream[i + 1], fx.Stream[i + 2]);
            var center = Vertex(0);
            var right = Vertex(10) - center;
            var up = Vertex(20) - center;
            Require(System.Numerics.Vector3.Distance(center, new(3, 2, 1)) < .0001f, "Attachment position");
            if (basis == 2)
                Require(Math.Abs(right.Z + .5f * MathF.Sin(.7f)) < .0001f, "World direction");
            else
            {
                Require(
                    Math.Abs(System.Numerics.Vector3.TransformNormal(right, camera).Z) < .0001f,
                    "Billboard yaw"
                );
                if (basis is 5 or 6)
                    Require(
                        Math.Abs(System.Numerics.Vector3.TransformNormal(up, camera).Z) < .0001f,
                        "Billboard pitch"
                    );
                else
                    Require(Math.Abs(up.Y - .5f) < .0001f, "Axis lock");
            }
            Log($"Direction {basis} OK");
        }
        foreach (int basis in new[] { 5, 6 })
        {
            byte[] Vertex(float x, float y) =>
                [
                    .. BitConverter.GetBytes((Half)x),
                    .. BitConverter.GetBytes((Half)y),
                    .. new byte[12],
                    255,
                    255,
                    255,
                    255,
                    .. new byte[16],
                ];
            var mesh = new Effect(
                sample.Packs,
                Block(
                    "AVFX",
                    Block("Schd", Block("Item", Number("TlNo", 0))),
                    Block("TmLn", Block("Item", Number("EmNo", 0), Number("EdTm", 30))),
                    Block("Emit", Block("Rot", Curve("Y", .7f)), Block("ItPr", Number("TgtB", 0))),
                    Block(
                        "Modl",
                        Block("VDrw", Vertex(0, 0), Vertex(1, 0), Vertex(0, 1)),
                        Block("VIdx", new byte[] { 0, 0, 1, 0, 2, 0 })
                    ),
                    Block("Ptcl", Number("PrVT", 13), Number("RBDT", basis), Block("Data", Number("MNO", 0)))
                ),
                token
            );
            foreach (float angle in new[] { -.8f, .7f, 1.5f })
            {
                var camera = System.Numerics.Matrix4x4.CreateFromYawPitchRoll(angle, .72f, 0);
                mesh.Build(.1f, camera);
                System.Numerics.Vector3 At(int i) =>
                    new(mesh.Stream[i], mesh.Stream[i + 1], mesh.Stream[i + 2]);
                Require(
                    mesh.HasModels
                        && mesh.Used == 30
                        && System.Numerics.Vector3.Distance(
                            System.Numerics.Vector3.TransformNormal(At(10) - At(0), camera),
                            System.Numerics.Vector3.UnitX
                        ) < .0001f
                        && System.Numerics.Vector3.Distance(
                            System.Numerics.Vector3.TransformNormal(At(20) - At(0), camera),
                            System.Numerics.Vector3.UnitY
                        ) < .0001f,
                    "Screen-facing mesh"
                );
            }
            Log($"Mesh billboard {basis} OK");
        }
        {
            var raw = Block(
                "AVFX",
                Block("Schd", Block("Item", Number("TlNo", 0))),
                Block("TmLn", Block("Item", Number("EmNo", 0), Number("EdTm", 24))),
                Block(
                    "Emit",
                    Number("EVT", 4),
                    Curve("CrC", 4),
                    Curve("CrI", 24),
                    Block("ItPr", Number("TgtB", 0), Number("CrCn", 0), Number("GenD", 2), Number("bGD", 1)),
                    Block("Data", Number("GeMT", 3), Number("DivX", 4), Number("DivY", 1), Curve("Rad", 2))
                ),
                Block("Ptcl", Number("PrVT", 9), Block("Data", Curve("Cnt", 4)))
            );
            var batch = new Effect(sample.Packs, raw, token);
            batch.Build(3 / 60f, System.Numerics.Matrix4x4.Identity);
            Require(batch.Used == 120, "Generation delay");
            batch.Build(9 / 60f, System.Numerics.Matrix4x4.Identity);
            Require(batch.Used == 480, "Staggered burst");
            var centers = Enumerable
                .Range(0, 4)
                .Select(i => (MathF.Round(batch.Stream[120 * i]), MathF.Round(batch.Stream[120 * i + 2])))
                .ToHashSet();
            Require(centers.SetEquals([(2, 0), (-2, 0), (0, 2), (0, -2)]), "Ordered cylinder");
            Log("Ordered emission + generation delay OK");
        }
        foreach (int kind in new[] { 3, 4 })
        {
            byte[] file = Block(
                "AVFX",
                Block("Schd", Block("Item", Number("TlNo", 0))),
                Block("TmLn", Block("Item", Number("EmNo", 0), Number("EdTm", 30))),
                Block(
                    "Emit",
                    Number("EVT", kind),
                    Curve("CrC", 32),
                    Block("ItPr", Number("TgtB", 0)),
                    Block("Data", Curve(kind == 3 ? "Rads" : "Rad", 2), Curve("Len", 4))
                ),
                Block("Ptcl", Number("PrVT", 3), Block("Data", Curve("Len", .1f)))
            );
            var effect = new Effect(sample.Packs, file, token);
            effect.Build(0, System.Numerics.Matrix4x4.Identity);
            Require(effect.Used == 32 * 60, "Emitter count");
            var positions = Enumerable
                .Range(0, 32)
                .Select(i => new System.Numerics.Vector3(
                    effect.Stream[i * 60] + .025f,
                    effect.Stream[i * 60 + 1],
                    effect.Stream[i * 60 + 2]
                ))
                .ToArray();
            Require(
                positions.All(p =>
                    Math.Abs((kind == 3 ? p.LengthSquared() : p.X * p.X + p.Z * p.Z) - 4) < .001f
                )
                    && positions.Max(p => p.Z) - positions.Min(p => p.Z) > 2
                    && positions.Max(p => p.Y) - positions.Min(p => p.Y) > 2,
                "Emitter depth"
            );
            Log($"Emitter {kind} spatial distribution OK");
        }
        await CheckEffects(sample, sample.Packs.GetFile("vfx/benchmark/eff/de0.avfx").GetData());
        Log("DONE");
    }
}
