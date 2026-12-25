namespace FastFileLib;

internal sealed partial class InlineAssetReader
{
    private string MenuList()
    {
        int h = Take(12);
        string name = Name(h);
        int menus = CountedArray(h + 4, 4);
        int end = _cursor;
        for (int p = menus; p < end; p += 4)
            if (Word(p) >= Insert) Menu();
        return name;
    }

    private int BackgroundOffset => wii ? 0x58 : pc ? 0x98 : 0xA4;

    private void Window(int h)
    {
        Text(Word(h));
        Text(Word(h + (wii ? 0x2C : 0x34)));
        if (Word(h + BackgroundOffset) >= Insert) Material();
    }

    private void Menu()
    {
        int size = wii ? 0xC8 : pc ? 0x120 : Cod4 ? 0x134 : 0x138;
        int h = Take(size);
        Window(h);
        Text(Word(h + BackgroundOffset + 4));
        int open = h + size - (wii ? 0x44 : 0x5C);
        for (int p = open; p < open + 16; p += 4) Text(Word(p));
        Keys(open + 16);
        Statement(open + 20);
        Text(Word(open + 28));
        Text(Word(open + 32));
        Statement(h + size - 20);
        Statement(h + size - 12);

        uint count = Word(h + BackgroundOffset + 12);
        uint items = Word(h + size - 4);
        Require(items == Inline || items == 0 && count == 0);
        int list = Take(count, 4);
        int end = _cursor;
        for (int p = list; p < end; p += 4)
        {
            Require(Word(p) is 0 or Inline);
            if (Word(p) == Inline) MenuItem();
        }
    }

    private void Keys(int field)
    {
        while (Word(field) != 0)
        {
            int key = Take(12);
            Text(Word(key + 4));
            field = key + 8;
        }
    }

    private void Statement(int field)
    {
        if (Word(field + 4) == 0) return;
        int entries = Take(Word(field), 4);
        int end = _cursor;
        for (int p = entries; p < end; p += 4)
        {
            if (Word(p) != Inline) continue;
            int token = Take(12);
            Require(Word(token) <= 1);
            if (Word(token) == 1 && Word(token + 4) == 2) Text(Word(token + 8));
        }
    }

    private void MenuItem()
    {
        int size = wii ? 0x120 : pc ? 0x178 : Cod4 ? 0x1D4 : 0x1D8;
        int h = Take(size);
        Window(h);
        int text = h + (wii ? 0x88 : pc ? 0xE0 : 0x134);
        uint type = wii ? data[h + 0x70] : Word(text - 44);
        Text(Word(text));
        int keys = h + size - (pc || wii ? 0x60 : 0x6C);
        for (int p = text + 12; p < keys; p += 4) Text(Word(p));
        Keys(keys);
        Text(Word(keys + 4));
        Require(Word(keys + 12) < Insert); // Inline focus sounds have a separate layout.
        uint typeData = Word(h + size - 72);
        if (typeData != 0)
        {
            switch (type)
            {
                case 0 or 4 or 9 or 10 or 11 or 14 or 16 or 17 or 18 or 22 or 23:
                    Take(32);
                    break;
                case 6:
                    ListBox();
                    break;
                case 12:
                    // Two arrays of strings, then numeric options and the count/flags.
                    int multi = Take(wii ? 100 : 392);
                    int end = multi + (wii ? 64 : 256);
                    for (int p = multi; p < end; p += 4) Text(Word(p));
                    break;
                case 13:
                    Text(typeData);
                    break;
                default:
                    Require(typeData < Insert);
                    break;
            }
        }
        for (int p = h + size - 64; p < h + size; p += 8) Statement(p);
    }

    private void ListBox()
    {
        int size = wii ? 160 : pc ? 364 : Cod4 ? 360 : 384;
        int list = Take(size);
        Text(Word(list + (wii ? 128 : pc ? 288 : 308)));
        for (int p = list + size - (Cod4 ? 4 : 12); p < list + size; p += 4)
            if (Word(p) >= Insert) Material();
    }
}
