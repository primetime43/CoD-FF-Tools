namespace FastFileLib;

internal sealed partial class Mw2Pc64AssetReader
{
    private string? TechSet()
    {
        int set = Take(408);
        string? name = Text(set);
        Require(!HasData(set + 16));
        for (int slot = 0; slot < 48; slot++)
        {
            if (!HasData(set + 24 + slot * 8)) continue;
            int technique = Take(16);
            int count = H(technique + 10);
            Require(count > 0);
            int passes = Take(count, 40);
            for (int i = 0; i < count; i++)
            {
                int pass = passes + i * 40;
                if (HasData(pass)) Text(Take(176)); // vertex declaration
                for (int stage = 1; stage <= 2; stage++)
                {
                    if (!HasData(pass + stage * 8)) continue;
                    int shader = Take(32);
                    Text(shader);
                    ArrayAt(shader + 16, H(shader + 24), 4);
                }
                int n = data[pass + 24] + data[pass + 25] + data[pass + 26];
                int args = ArrayAt(pass + 32, n, 16);
                for (int j = 0; args >= 0 && j < n; j++)
                {
                    int arg = args + j * 16;
                    if (H(arg) is 1 or 7 && HasData(arg + 8)) Take(16);
                }
            }
            Text(technique);
        }
        return name;
    }

    private void Image(int field)
    {
        if (!HasData(field)) return;
        int image = Take(40);
        Text(image + 32);
        if (HasData(image)) Take(U(Take(16) + 12));
    }

    private string? Material()
    {
        int mat = Take(120);
        string? name = Text(mat);
        if (HasData(mat + 88)) TechSet();
        int count = data[mat + 80];
        int textures = ArrayAt(mat + 96, count, 16);
        for (int i = 0; textures >= 0 && i < count; i++)
        {
            int texture = textures + i * 16;
            Require(data[texture + 7] != 11); // water has a separate union layout
            Image(texture + 8);
        }
        ArrayAt(mat + 104, data[mat + 81], 32);
        ArrayAt(mat + 112, data[mat + 82], 8);
        return name;
    }

    private string? Model()
    {
        int model = Take(408);
        string? name = Text(model);
        int bones = data[model + 8], children = bones - data[model + 9], count = data[model + 10];
        ArrayAt(model + 40, bones, 2);
        ArrayAt(model + 48, children, 1);
        ArrayAt(model + 56, children, 8);
        ArrayAt(model + 64, children, 12);
        ArrayAt(model + 72, bones, 1);
        ArrayAt(model + 80, bones, 32);
        int materials = ArrayAt(model + 88, count, 8);
        for (int i = 0; materials >= 0 && i < count; i++)
            if (HasData(materials + i * 8)) Material();
        for (int i = 0; i < 4; i++)
        {
            int lod = model + 96 + 56 * i;
            if (!HasData(lod + 8)) continue;
            int mesh = Take(48);
            Text(mesh);
            int n = H(mesh + 16);
            Require(n == H(lod + 4));
            int surfaces = ArrayAt(mesh + 8, n, 88);
            for (int j = 0; surfaces >= 0 && j < n; j++)
            {
                int surface = surfaces + j * 88;
                int blends = 0;
                for (int k = 0; k < 4; k++) blends += (2 * k + 1) * H(surface + 24 + k * 2);
                ArrayAt(surface + 32, blends, 2);
                ArrayAt(surface + 40, H(surface + 2), 32);
                int rigidCount = U(surface + 48);
                int rigid = ArrayAt(surface + 56, rigidCount, 16);
                for (int k = 0; rigid >= 0 && k < rigidCount; k++)
                    Require(!HasData(rigid + k * 16 + 8));
                ArrayAt(surface + 16, H(surface + 4), 6);
            }
        }
        Require(Ptr(model + 328) == 0 && U(model + 336) == 0);
        ArrayAt(model + 344, bones, 28);
        Require(!HasData(model + 392) && !HasData(model + 400));
        return name;
    }
}
