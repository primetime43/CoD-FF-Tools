// =============================================================================
// IW4 (MW2 PS3) zone reader — ported from Jacob Schroeder's FastFile
//   https://github.com/jacob-schroeder/FastFile
// Ports: FastFile.Logic/Assets/Readers/MenufileReader.cs and MenuReader.cs.
// PC uses one player slot, two sound expressions and a different item/list-box
// layout. PS3 keeps its four-player arrays and transition records.
// =============================================================================

namespace FastFileLib.Iw4;

internal static class MenufileReader
{
    // Both PS3 patch samples share fullscreen entries between the SD and HD arrays.
    // Require one consistent array base and matching SD/HD neighbours. Leave the
    // alias pointers untouched until the loader's LARGE allocations are verified.
    internal static void MatchHudLists(MenuList[] lists, int largeSize)
    {
        foreach (var hd in lists)
        {
            if (hd.Menus?.Result is not { } slots || !slots.Any(s => s.Kind == PointerKind.Offset))
                continue;
            var candidates = lists.Where(sd => sd.Offset < hd.Offset &&
                sd.Menus?.Result is { } source && source.Length == slots.Length &&
                MatchesHudSlots(source, slots, largeSize)).Take(2).ToArray();
            if (candidates is [var match])
                MatchHudItems(match, hd, largeSize);
        }
    }

    private static bool MatchesHudSlots(ZonePointer<MenuDef>[] source, ZonePointer<MenuDef>[] slots, int largeSize)
    {
        int? arrayBase = null;
        int aliases = 0, pairs = 0;
        for (int i = 0; i < slots.Length; i++)
        {
            if (source[i].Kind != PointerKind.Inline || source[i].Result?.GetDisplayName is not { Length: > 0 } name)
                return false;
            var slot = slots[i];
            if (slot.Kind == PointerKind.Inline)
            {
                if (slot.Result?.GetDisplayName is not { Length: > 0 } hdName ||
                    !hdName.EndsWith("_hd", StringComparison.Ordinal) ||
                    name != hdName[..^3] && name != hdName[..^3] + "_sd")
                    return false;
                pairs++;
                continue;
            }

            int start = slot.Offset - i * sizeof(int);
            if (slot.Kind != PointerKind.Offset || slot.StreamBlockIndex != (int)ZoneStreamBlock.Large ||
                start < 0 || start % sizeof(int) != 0 || start + slots.Length * sizeof(int) > largeSize ||
                name.EndsWith("_sd", StringComparison.Ordinal) || arrayBase != null && arrayBase != start)
                return false;
            arrayBase = start;
            aliases++;
        }
        return aliases >= 2 && pairs > 0;
    }

    private static void MatchHudItems(MenuList sd, MenuList hd, int largeSize)
    {
        var source = sd.Menus!.Result!;
        var slots = hd.Menus!.Result!;

        hd.InferredHudSource = sd;
        for (int i = 0; i < slots.Length; i++)
        {
            if (slots[i].Result?.Items?.Result is not { } items ||
                source[i].Result?.Items?.Result is not { } originals || items.Length != originals.Length)
                continue;

            for (int j = 0; j < items.Length; j++)
            {
                if (items[j].Result is { } item && originals[j].Result is { } original)
                    MatchHudItem(item, original, largeSize);
            }
        }
    }

    private static void MatchHudItem(ItemDef item, ItemDef original, int largeSize)
    {
        bool IsShared(Pointer? p) => p is { Kind: PointerKind.Offset, StreamBlockIndex: (int)ZoneStreamBlock.Large }
            && p.Offset < largeSize;

        if (item.Window is not { } window || original.Window is not { } other ||
            item.Type != original.Type || item.TextAlignMode != original.TextAlignMode ||
            window.Style != other.Style || window.OwnerDraw != other.OwnerDraw ||
            window.Name != other.Name && !(IsShared(window.NamePtr) && other.Name.Length > 0))
            return;

        if (IsShared(window.NamePtr) && other.Name.Length > 0)
            item.InferredName = other.Name;
        if (IsShared(item.Text) && original.Text is { Kind: PointerKind.Inline, Result: { Length: > 0 } text })
            item.InferredText = text;
        if (IsShared(window.Background) && other.Background is { Kind: PointerKind.Inline, Result: { } material })
            item.InferredBackground = material;
    }

    public static BaseAsset Read(ref ZoneReadContext context)
    {
        var asset = new MenuList { Offset = context.Position };

        asset.NamePtr = context.ReadPointer<string>();
        asset.MenuCount = context.ReadInt32();
        var menusPointer = context.ReadPointer<ZonePointer<MenuDef>[]>();

        if (context.IsPC && (asset.MenuCount is < 0 or > 10_000 ||
            menusPointer.Kind != (asset.MenuCount == 0 ? PointerKind.Null : PointerKind.Inline)))
            throw new InvalidDataException("Invalid PC menu list.");

        // Heuristic from the reference: a "menufile" whose count is implausible is actually a
        // single inline menuDef; rewind and read it as one menu (dynamicFlagCount 2).
        if (!context.IsPC && (asset.MenuCount is < 0 or > 10_000
            || (asset.MenuCount == 0 && (asset.NamePtr.Kind != PointerKind.Null || menusPointer.Kind != PointerKind.Null))))
        {
            context.Position = asset.Offset;
            return MenuReader.Read(ref context, windowDynamicFlagCount: 2);
        }

        context.ResolveInlinePointer(asset.NamePtr, GenericReader.ReadStringPointerValue);
        context.ResolveInlinePointer(
            menusPointer,
            (ref ZoneReadContext pointerContext, ZonePointer<ZonePointer<MenuDef>[]> pointer) =>
            {
                var pointers = new ZonePointer<MenuDef>[asset.MenuCount];
                for (var i = 0; i < asset.MenuCount; i++)
                    pointers[i] = pointerContext.ReadAssetAlias<MenuDef>();

                pointer.SetResult(pointers);

                foreach (var menuPointer in pointers)
                {
                    pointerContext.ResolveInlinePointer(
                        menuPointer,
                        (ref ZoneReadContext menuContext, ZonePointer<MenuDef> resolvedMenuPointer) =>
                        {
                            var value = menuContext.ReadPointerValue(resolvedMenuPointer, MenuReader.Read);
                            resolvedMenuPointer.SetResult(value);
                        });
                }
            });
        asset.Menus = menusPointer;

        return asset;
    }
}

internal static class MenuReader
{
    public static MenuDef Read(ref ZoneReadContext context) => Read(ref context, null);

    public static MenuDef Read(ref ZoneReadContext context, int? windowDynamicFlagCount)
    {
        int assetOffset = context.Position;
        var asset = new MenuDef
        {
            Offset = context.Position,
            Window = ReadWindow(ref context, resolvePointers: false, windowDynamicFlagCount),
            WindowSize = context.Position - assetOffset,
            FontPtr = ReadStringPointer(ref context, resolve: false),
            Fullscreen = context.ReadInt32(),
            ItemCount = context.ReadInt32(),
            FontIndex = context.ReadInt32(),
        };

        ReadInt32Array(ref context, asset.CursorItems, context.IsPC ? 1 : asset.CursorItems.Length);

        asset.FadeCycle = context.ReadInt32();
        asset.FadeClamp = context.ReadFloat();
        asset.FadeAmount = context.ReadFloat();
        asset.FadeInAmount = context.ReadFloat();
        asset.BlurRadius = context.ReadFloat();

        asset.OnOpen = ReadMenuEventHandlerSetPointer(ref context, resolve: false);
        asset.OnRequestClose = ReadMenuEventHandlerSetPointer(ref context, resolve: false);
        asset.OnClose = ReadMenuEventHandlerSetPointer(ref context, resolve: false);
        asset.OnEsc = ReadMenuEventHandlerSetPointer(ref context, resolve: false);
        asset.ExecKeys = ReadItemKeyHandlerPointer(ref context, resolve: false);
        asset.VisibleExp = ReadStatementPointer(ref context, resolve: false);
        asset.AllowedBinding = ReadStringPointer(ref context, resolve: false);
        asset.SoundName = ReadStringPointer(ref context, resolve: false);
        asset.ImageTrack = context.ReadInt32();

        asset.FocusColor = context.ReadVec4();
        asset.RectXExp = ReadStatementPointer(ref context, resolve: false);
        asset.RectYExp = ReadStatementPointer(ref context, resolve: false);
        asset.RectHExp = ReadStatementPointer(ref context, resolve: false);
        asset.RectWExp = ReadStatementPointer(ref context, resolve: false);

        if (context.IsPC)
        {
            asset.OpenSoundExp = ReadStatementPointer(ref context, resolve: false);
            asset.CloseSoundExp = ReadStatementPointer(ref context, resolve: false);
        }
        asset.Items = context.ReadPointer<ZonePointer<ItemDef>[]>();
        if (!context.IsPC && (asset.ItemCount < 0 || asset.ItemCount > context.Span.Length / 4 ||
            (asset.ItemCount > 0 && asset.Items.Kind == PointerKind.Null)))
            throw new InvalidDataException($"Invalid PS3 item array at 0x{asset.Offset:X}.");
        if (context.IsPC && (asset.ItemCount is < 0 or > 100_000 ||
            (asset.ItemCount > 0 && asset.Items.Kind != PointerKind.Inline)))
            throw new InvalidDataException($"Invalid PC item array at 0x{asset.Offset:X}.");

        if (context.IsPC)
            context.Skip(112);
        else
        {
            asset.ScaleTransition = ReadMenuTransitions(ref context);
            asset.AlphaTransition = ReadMenuTransitions(ref context);
            asset.XTransition = ReadMenuTransitions(ref context);
            asset.YTransition = ReadMenuTransitions(ref context);
        }

        asset.ExpressionData = ReadExpressionSupportingDataPointer(ref context, resolve: false);

        ResolveMenuDefPointers(ref context, asset);

        return asset;
    }

    private static Window ReadWindow(ref ZoneReadContext context, bool resolvePointers = true, int? dynamicFlagCount = null)
    {
        var window = new Window
        {
            NamePtr = ReadStringPointer(ref context, resolvePointers),
            Rect = ReadRectangle(ref context),
            RectClient = ReadRectangle(ref context),
            GroupPtr = ReadStringPointer(ref context, resolvePointers),
            Style = context.ReadInt32(),
            Border = context.ReadInt32(),
            OwnerDraw = context.ReadInt32(),
            OwnerDrawFlags = context.ReadInt32(),
            BorderSize = context.ReadFloat(),
            StaticFlags = context.ReadInt32(),
        };

        ReadInt32Array(ref context, window.DynamicFlags, context.IsPC ? 1 : dynamicFlagCount ?? window.DynamicFlags.Length);

        window.NextTime = context.ReadInt32();
        window.ForeColor = context.ReadVec4();
        window.BackColor = context.ReadVec4();
        window.BorderColor = context.ReadVec4();
        window.OutlineColor = context.ReadVec4();
        window.DisableColor = context.ReadVec4();
        window.Background = context.ReadAssetAlias<Material>();
        if (resolvePointers)
        {
            context.ResolveInlinePointer(
                window.Background,
                (ref ZoneReadContext pointerContext, ZonePointer<Material> pointer) =>
                    pointer.SetResult(pointerContext.ReadPointerValue(pointer, MaterialReader.Read)));
        }

        return window;
    }

    private static void ResolveWindowPointers(ref ZoneReadContext context, Window window)
    {
        context.ResolveInlinePointer(window.NamePtr!, GenericReader.ReadStringPointerValue);
        context.ResolveInlinePointer(window.GroupPtr!, GenericReader.ReadStringPointerValue);
        context.ResolveInlinePointer(
            window.Background!,
            (ref ZoneReadContext pointerContext, ZonePointer<Material> pointer) =>
                pointer.SetResult(pointerContext.ReadPointerValue(pointer, MaterialReader.Read)));
    }

    private static void ResolveMenuDefPointers(ref ZoneReadContext context, MenuDef asset)
    {
        context.ResolveInlinePointer(asset.ExpressionData!, ReadExpressionSupportingDataPointerValue);
        ResolveWindowPointers(ref context, asset.Window!);
        context.ResolveInlinePointer(asset.FontPtr!, GenericReader.ReadStringPointerValue);
        context.ResolveInlinePointer(asset.OnOpen!, ReadMenuEventHandlerSetPointerValue);
        context.ResolveInlinePointer(asset.OnRequestClose!, ReadMenuEventHandlerSetPointerValue);
        context.ResolveInlinePointer(asset.OnClose!, ReadMenuEventHandlerSetPointerValue);
        context.ResolveInlinePointer(asset.OnEsc!, ReadMenuEventHandlerSetPointerValue);
        context.ResolveInlinePointer(asset.ExecKeys!, ReadItemKeyHandlerPointerValue);
        context.ResolveInlinePointer(asset.VisibleExp!, ReadStatementPointerValue);
        context.ResolveInlinePointer(asset.AllowedBinding!, GenericReader.ReadStringPointerValue);
        context.ResolveInlinePointer(asset.SoundName!, GenericReader.ReadStringPointerValue);
        context.ResolveInlinePointer(asset.RectXExp!, ReadStatementPointerValue);
        context.ResolveInlinePointer(asset.RectYExp!, ReadStatementPointerValue);
        context.ResolveInlinePointer(asset.RectHExp!, ReadStatementPointerValue);
        context.ResolveInlinePointer(asset.RectWExp!, ReadStatementPointerValue);
        if (context.IsPC)
        {
            context.ResolveInlinePointer(asset.OpenSoundExp!, ReadStatementPointerValue);
            context.ResolveInlinePointer(asset.CloseSoundExp!, ReadStatementPointerValue);
        }
        // Queue items after the menu's name and other inline fields even when
        // there is no later asset or sibling menu waiting in the resolver queue.
        context.ResolveInlinePointer(asset.Items!, ReadItems);

        void ReadItems(ref ZoneReadContext pointerContext, ZonePointer<ZonePointer<ItemDef>[]> pointer)
        {
            var items = ReadPointerArray<ItemDef>(ref pointerContext, asset.ItemCount);
            pointer.SetResult(items);
            foreach (var itemPointer in items)
                pointerContext.ResolveInlinePointer(itemPointer, ReadItemDefPointerValue);
        }
    }

    private static RectangleDef ReadRectangle(ref ZoneReadContext context)
    {
        var rectangle = new RectangleDef
        {
            X = context.ReadFloat(),
            Y = context.ReadFloat(),
            W = context.ReadFloat(),
            H = context.ReadFloat(),
            HorzAlign = context.ReadByte(),
            VertAlign = context.ReadByte(),
        };
        rectangle.AlignmentPadding = context.ReadUInt16();
        return rectangle;
    }

    private static ItemDef ReadItemDef(ref ZoneReadContext context)
    {
        var item = new ItemDef
        {
            Window = ReadWindow(ref context),
        };

        for (var i = 0; i < (context.IsPC ? 1 : item.TextRect.Length); i++)
            item.TextRect[i] = ReadRectangle(ref context);

        item.Type = context.ReadInt32();
        item.DataType = context.ReadInt32();
        item.Align = context.ReadInt32();
        item.FontEnum = context.ReadInt32();
        item.TextAlignMode = context.ReadInt32();
        item.TextAlignX = context.ReadFloat();
        item.TextAlignY = context.ReadFloat();
        item.TextScale = context.ReadFloat();
        item.TextStyle = context.ReadInt32();
        item.GameMsgWindowIndex = context.ReadInt32();
        item.GameMsgWindowMode = context.ReadInt32();
        item.Text = ReadStringPointer(ref context);
        item.TextSaveGameInfo = context.ReadInt32();
        // The serialized parent is a runtime back-pointer. Preserve its raw
        // value without treating it as a packed zone address.
        item.Parent = new ZonePointer<MenuDef>(context.ReadInt32());
        item.MouseEnterText = ReadMenuEventHandlerSetPointer(ref context);
        item.MouseExitText = ReadMenuEventHandlerSetPointer(ref context);
        item.MouseEnter = ReadMenuEventHandlerSetPointer(ref context);
        item.MouseExit = ReadMenuEventHandlerSetPointer(ref context);
        item.Action = ReadMenuEventHandlerSetPointer(ref context);
        item.Accept = ReadMenuEventHandlerSetPointer(ref context);
        item.OnFocus = ReadMenuEventHandlerSetPointer(ref context);
        item.LeaveFocus = ReadMenuEventHandlerSetPointer(ref context);
        item.Dvar = ReadStringPointer(ref context);
        item.DvarTest = ReadStringPointer(ref context);
        item.OnKey = ReadItemKeyHandlerPointer(ref context);
        item.EnableDvar = ReadStringPointer(ref context);
        if (context.IsPC) item.LocalVar = ReadStringPointer(ref context);
        item.DvarFlags = context.ReadInt32();
        item.FocusSound = context.ReadPointer<SndAliasList>();
        item.Special = context.ReadFloat();
        ReadInt32Array(ref context, item.CursorPos, context.IsPC ? 1 : item.CursorPos.Length);
        item.TypeData = ReadItemDefData(ref context, item.Type);
        item.ImageTrack = context.ReadInt32();
        item.FloatExpressionCount = context.ReadInt32();
        item.FloatExpressions = context.ReadInlinePointer<ItemFloatExpression[]>(
            (ref ZoneReadContext pointerContext, ZonePointer<ItemFloatExpression[]> pointer) =>
            {
                var values = ReadArray(ref pointerContext, item.FloatExpressionCount, ReadItemFloatExpression);
                pointer.SetResult(values);
            });
        item.VisibleExp = ReadStatementPointer(ref context);
        item.DisabledExp = ReadStatementPointer(ref context);
        item.TextExp = ReadStatementPointer(ref context);
        item.MaterialExp = ReadStatementPointer(ref context);
        item.GlowColor = context.ReadVec4();
        item.DecayActive = context.ReadBool();
        item.DecayActivePadding0 = context.ReadByte();
        item.DecayActivePadding1 = context.ReadByte();
        item.DecayActivePadding2 = context.ReadByte();
        item.FxBirthTime = context.ReadInt32();
        item.FxLetterTime = context.ReadInt32();
        item.FxDecayStartTime = context.ReadInt32();
        item.FxDecayDuration = context.ReadInt32();
        item.LastSoundPlayedTime = context.ReadInt32();

        return item;
    }

    // A union has several views of the same word. Only the selected member
    // is a reference and participates in LARGE resolution and coverage.
    private static void ResolveUnion<T>(ref ZoneReadContext context, int field, ZonePointer<T> pointer,
        ZonePointerResolver<T> resolver)
    {
        context.Blocks?.LargeWalk?.Direct(field, pointer);
        context.ResolveInlinePointer(pointer, resolver);
    }

    private static ItemDefData ReadItemDefData(ref ZoneReadContext context, int itemType)
    {
        var raw = context.ReadInt32();
        var data = new ItemDefData
        {
            Raw = raw,
            ListBox = new ZonePointer<ListBoxDef>(raw),
            EditField = new ZonePointer<EditFieldDef>(raw),
            Multi = new ZonePointer<MultiDef>(raw),
            EnumDvarName = new ZonePointer<string>(raw),
            NewsTicker = new ZonePointer<NewsTickerDef>(raw),
            TextScroll = new ZonePointer<TextScrollDef>(raw),
            Data = new ZonePointer<ItemDefRawData>(raw),
        };

        switch (itemType)
        {
            case 0 when context.IsPC:
                ResolveUnion(ref context, context.Position - 4, data.Data, ReadRawItemDataPointerValue);
                break;
            // IW4 text items use the same 32-byte edit field union member.
            case 0:
            case 4:
            case 9:
            case 16:
            case 17:
            case 18:
            case 10 or 11 or 14 when context.IsPC:
            case 22:
            case 23:
                ResolveUnion(ref context, context.Position - 4, data.EditField, ReadEditFieldDefPointerValue);
                break;
            case 6:
                ResolveUnion(ref context, context.Position - 4, data.ListBox, ReadListBoxDefPointerValue);
                break;
            case 10:
            case 12:
                ResolveUnion(ref context, context.Position - 4, data.Multi, ReadMultiDefPointerValue);
                break;
            case 13:
                ResolveUnion(ref context, context.Position - 4, data.EnumDvarName, GenericReader.ReadStringPointerValue);
                break;
            case 20:
                ResolveUnion(ref context, context.Position - 4, data.NewsTicker, ReadNewsTickerDefPointerValue);
                break;
            case 21:
                ResolveUnion(ref context, context.Position - 4, data.TextScroll, ReadTextScrollDefPointerValue);
                break;
            default:
                context.Blocks?.LargeWalk?.Direct(context.Position - 4, data.Data);
                break;
        }

        return data;
    }

    private static void ReadRawItemDataPointerValue(ref ZoneReadContext context, ZonePointer<ItemDefRawData> pointer)
    {
        pointer.SetResult(context.ReadPointerValue(pointer, (ref ZoneReadContext valueContext) =>
        {
            var data = new ItemDefRawData();
            ReadInt32Array(ref valueContext, data.Words);
            return data;
        }));
    }

    private static Statement ReadStatement(ref ZoneReadContext context)
    {
        var statement = new Statement { NumEntries = context.ReadInt32() };

        statement.Entries = context.ReadInlinePointer<ExpressionEntry[]>(
            (ref ZoneReadContext pointerContext, ZonePointer<ExpressionEntry[]> pointer) =>
            {
                var entries = ReadArray(ref pointerContext, statement.NumEntries, ReadExpressionEntry);
                pointer.SetResult(entries);
            });
        if (!context.IsPC && (statement.NumEntries < 0 ||
            statement.NumEntries > 0 && statement.Entries.Kind == PointerKind.Null))
            throw new InvalidDataException($"Invalid menu expression array at 0x{context.Position - 8:X}.");
        statement.SupportingData = ReadExpressionSupportingDataPointer(ref context, resolve: false);
        statement.LastExecuteTime = context.ReadInt32();
        statement.LastResult = ReadOperand(ref context);

        return statement;
    }

    private static ExpressionEntry ReadExpressionEntry(ref ZoneReadContext context)
    {
        var entry = new ExpressionEntry { Type = context.ReadInt32(), Data = new EntryInternalData() };

        var first = context.ReadInt32();
        entry.Data.Op = (OperationEnum)first;

        if (entry.Type != 1)
        {
            var second = context.ReadInt32();
            entry.Data.Operand = new Operand
            {
                DataType = (ExpDataType)first,
                Internals = new OperandInternalData
                {
                    IntVal = second,
                    FloatVal = BitConverter.Int32BitsToSingle(second),
                    StringVal = new ZonePointer<ExpressionString>(second),
                    Function = new ZonePointer<Statement>(second),
                },
            };
            return entry;
        }

        entry.Data.Operand = ReadOperandData(ref context, (ExpDataType)first);
        return entry;
    }

    private static Operand ReadOperand(ref ZoneReadContext context)
    {
        var dataType = (ExpDataType)context.ReadInt32();
        return ReadOperandData(ref context, dataType);
    }

    private static Operand ReadOperandData(ref ZoneReadContext context, ExpDataType dataType)
    {
        var raw = context.ReadInt32();
        var operand = new Operand
        {
            DataType = dataType,
            Internals = new OperandInternalData
            {
                IntVal = raw,
                FloatVal = BitConverter.Int32BitsToSingle(raw),
                StringVal = new ZonePointer<ExpressionString>(raw),
                Function = new ZonePointer<Statement>(raw),
            },
        };

        switch (operand.DataType)
        {
            case ExpDataType.VAL_STRING:
                context.Blocks?.LargeWalk?.Direct(context.Position - 4, operand.Internals.StringVal!);
                context.ResolveInlinePointer(operand.Internals.StringVal!, ReadExpressionStringPointerValue);
                break;
            case ExpDataType.VAL_FUNCTION:
                context.Blocks?.LargeWalk?.Direct(context.Position - 4, operand.Internals.Function!);
                context.ResolveInlinePointer(operand.Internals.Function!, ReadStatementPointerValue);
                break;
        }

        return operand;
    }

    private static MenuEventHandlerSet ReadMenuEventHandlerSet(ref ZoneReadContext context)
    {
        var set = new MenuEventHandlerSet { EventHandlerCount = context.ReadInt32() };

        set.EventHandlers = context.ReadInlinePointer<ZonePointer<MenuEventHandler>[]>(
            (ref ZoneReadContext pointerContext, ZonePointer<ZonePointer<MenuEventHandler>[]> pointer) =>
            {
                var eventHandlers = ReadPointerArray<MenuEventHandler>(ref pointerContext, set.EventHandlerCount);
                pointer.SetResult(eventHandlers);

                foreach (var eventHandlerPointer in eventHandlers)
                    pointerContext.ResolveInlinePointer(eventHandlerPointer, ReadMenuEventHandlerPointerValue);
            });

        if (!context.IsPC && (set.EventHandlerCount < 0 ||
            set.EventHandlerCount > 0 && set.EventHandlers.Kind == PointerKind.Null))
            throw new InvalidDataException($"Invalid menu event array at 0x{context.Position - 8:X}.");
        return set;
    }

    private static MenuEventHandler ReadMenuEventHandler(ref ZoneReadContext context)
    {
        var raw = context.ReadInt32();
        var handler = new MenuEventHandler
        {
            EventData = new EventData
            {
                Raw = raw,
                UnconditionalScript = new ZonePointer<string>(raw),
                ConditionalScript = new ZonePointer<ConditionalScript>(raw),
                ElseScript = new ZonePointer<MenuEventHandlerSet>(raw),
                SetLocalVarData = new ZonePointer<SetLocalVarData>(raw),
            },
            EventType = context.ReadByte(),
        };
        handler.EventTypePadding0 = context.ReadByte();
        handler.EventTypePadding1 = context.ReadByte();
        handler.EventTypePadding2 = context.ReadByte();

        switch (handler.EventType)
        {
            case 0:
                ResolveUnion(ref context, context.Position - 8, handler.EventData.UnconditionalScript!, GenericReader.ReadStringPointerValue);
                break;
            case 1:
                ResolveUnion(ref context, context.Position - 8, handler.EventData.ConditionalScript!, ReadConditionalScriptPointerValue);
                break;
            case 2:
                ResolveUnion(ref context, context.Position - 8, handler.EventData.ElseScript!, ReadMenuEventHandlerSetPointerValue);
                break;
            case 3:
            case 4:
            case 5:
            case 6:
                ResolveUnion(ref context, context.Position - 8, handler.EventData.SetLocalVarData!, ReadSetLocalVarDataPointerValue);
                break;
            default:
                context.Blocks?.LargeWalk?.Direct(context.Position - 8, handler.EventData.UnconditionalScript!);
                break;
        }

        return handler;
    }

    private static ConditionalScript ReadConditionalScript(ref ZoneReadContext context)
    {
        var script = new ConditionalScript
        {
            EventHandlerSet = ReadMenuEventHandlerSetPointer(ref context, resolve: false),
            EventExpression = ReadStatementPointer(ref context, resolve: false),
        };
        context.ResolveInlinePointer(script.EventExpression, ReadStatementPointerValue);
        context.ResolveInlinePointer(script.EventHandlerSet, ReadMenuEventHandlerSetPointerValue);
        return script;
    }

    private static SetLocalVarData ReadSetLocalVarData(ref ZoneReadContext context)
    {
        return new SetLocalVarData
        {
            LocalVarName = ReadStringPointer(ref context),
            Expression = ReadStatementPointer(ref context),
        };
    }

    private static ItemKeyHandler ReadItemKeyHandler(ref ZoneReadContext context)
    {
        return new ItemKeyHandler
        {
            Key = context.ReadInt32(),
            Action = ReadMenuEventHandlerSetPointer(ref context),
            Next = ReadItemKeyHandlerPointer(ref context),
        };
    }

    private static ItemFloatExpression ReadItemFloatExpression(ref ZoneReadContext context)
    {
        return new ItemFloatExpression
        {
            Target = (ItemFloatExpressionTarget)context.ReadInt32(),
            Expression = ReadStatementPointer(ref context),
        };
    }

    private static ListBoxDef ReadListBoxDef(ref ZoneReadContext context)
    {
        var listBox = new ListBoxDef();
        ReadInt32Array(ref context, listBox.StartPos, context.IsPC ? 1 : listBox.StartPos.Length);
        ReadInt32Array(ref context, listBox.EndPos, context.IsPC ? 1 : listBox.EndPos.Length);
        if (context.IsPC) context.Skip(4); // PC view count
        listBox.DrawPadding = context.ReadInt32();
        listBox.ElementWidth = context.ReadFloat();
        listBox.ElementHeight = context.ReadFloat();
        listBox.ElementStyle = context.ReadInt32();
        listBox.NumColumns = context.ReadInt32();
        for (var i = 0; i < listBox.ColumnInfo.Length; i++)
            listBox.ColumnInfo[i] = ReadColumnInfo(ref context);
        listBox.DoubleClick = ReadMenuEventHandlerSetPointer(ref context);
        listBox.NotSelectable = context.ReadInt32();
        listBox.NoScrollbars = context.ReadInt32();
        listBox.UsePaging = context.ReadInt32();
        listBox.SelectBorder = context.ReadVec4();
        listBox.SelectIcon = MaterialReader.ReadMaterialPointer(ref context);
        return listBox;
    }

    private static ColumnInfo ReadColumnInfo(ref ZoneReadContext context)
    {
        return new ColumnInfo
        {
            Pos = context.ReadInt32(),
            Width = context.ReadInt32(),
            MaxChars = context.ReadInt32(),
            Alignment = context.ReadInt32(),
        };
    }

    private static EditFieldDef ReadEditFieldDef(ref ZoneReadContext context)
    {
        return new EditFieldDef
        {
            MinVal = context.ReadFloat(),
            MaxVal = context.ReadFloat(),
            DefVal = context.ReadFloat(),
            Range = context.ReadFloat(),
            MaxChars = context.ReadInt32(),
            MaxCharsGotoNext = context.ReadInt32(),
            MaxPaintChars = context.ReadInt32(),
            PaintOffset = context.ReadInt32(),
        };
    }

    private static MultiDef ReadMultiDef(ref ZoneReadContext context)
    {
        var multi = new MultiDef();
        for (var i = 0; i < multi.DvarList.Length; i++)
            multi.DvarList[i] = ReadStringPointer(ref context);
        for (var i = 0; i < multi.DvarStr.Length; i++)
            multi.DvarStr[i] = ReadStringPointer(ref context);
        for (var i = 0; i < multi.DvarValue.Length; i++)
            multi.DvarValue[i] = context.ReadFloat();
        multi.Count = context.ReadInt32();
        multi.StrDef = context.ReadInt32();
        return multi;
    }

    private static NewsTickerDef ReadNewsTickerDef(ref ZoneReadContext context)
    {
        return new NewsTickerDef
        {
            FeedId = context.ReadInt32(),
            Speed = context.ReadInt32(),
            Spacing = context.ReadInt32(),
            LastTime = context.ReadInt32(),
            Start = context.ReadInt32(),
            End = context.ReadInt32(),
            X = context.ReadFloat(),
        };
    }

    private static TextScrollDef ReadTextScrollDef(ref ZoneReadContext context)
        => new() { StartTime = context.ReadInt32() };

    private static ExpressionSupportingData ReadExpressionSupportingData(ref ZoneReadContext context)
    {
        return new ExpressionSupportingData
        {
            UiFunctions = ReadUIFunctionList(ref context),
            StaticDvarList = ReadStaticDvarList(ref context),
            UiStrings = ReadStringList(ref context),
        };
    }

    private static UIFunctionList ReadUIFunctionList(ref ZoneReadContext context)
    {
        var list = new UIFunctionList { TotalFunctions = context.ReadInt32() };
        list.Functions = context.ReadInlinePointer<ZonePointer<Statement>[]>(
            (ref ZoneReadContext pointerContext, ZonePointer<ZonePointer<Statement>[]> pointer) =>
            {
                var functions = ReadPointerArray<Statement>(ref pointerContext, list.TotalFunctions);
                pointer.SetResult(functions);
                foreach (var functionPointer in functions)
                    pointerContext.ResolveInlinePointer(functionPointer, ReadStatementPointerValue);
            });
        return list;
    }

    private static StaticDvarList ReadStaticDvarList(ref ZoneReadContext context)
    {
        var list = new StaticDvarList { NumStaticDvars = context.ReadInt32() };
        list.StaticDvars = context.ReadInlinePointer<ZonePointer<StaticDvar>[]>(
            (ref ZoneReadContext pointerContext, ZonePointer<ZonePointer<StaticDvar>[]> pointer) =>
            {
                var staticDvars = ReadPointerArray<StaticDvar>(ref pointerContext, list.NumStaticDvars);
                pointer.SetResult(staticDvars);
                foreach (var staticDvarPointer in staticDvars)
                    pointerContext.ResolveInlinePointer(staticDvarPointer, ReadStaticDvarPointerValue);
            });
        return list;
    }

    private static StaticDvar ReadStaticDvar(ref ZoneReadContext context)
    {
        return new StaticDvar
        {
            Dvar = context.ReadPointer<Dvar>(),
            DvarName = ReadStringPointer(ref context),
        };
    }

    private static StringList ReadStringList(ref ZoneReadContext context)
    {
        var list = new StringList { TotalStrings = context.ReadInt32() };
        list.Strings = context.ReadInlinePointer<ZonePointer<string>[]>(
            (ref ZoneReadContext pointerContext, ZonePointer<ZonePointer<string>[]> pointer) =>
            {
                var strings = ReadPointerArray<string>(ref pointerContext, list.TotalStrings);
                pointer.SetResult(strings);
                foreach (var stringPointer in strings)
                    pointerContext.ResolveInlinePointer(stringPointer, GenericReader.ReadStringPointerValue);
            });
        return list;
    }

    private static MenuTransition[] ReadMenuTransitions(ref ZoneReadContext context)
        => ReadArray(ref context, 4, ReadMenuTransition);

    private static MenuTransition ReadMenuTransition(ref ZoneReadContext context)
    {
        return new MenuTransition
        {
            TransitionType = (TransitionType)context.ReadInt32(),
            TargetField = context.ReadInt32(),
            StartTime = context.ReadInt32(),
            StartVal = context.ReadFloat(),
            EndVal = context.ReadFloat(),
            Time = context.ReadFloat(),
            EndTriggerType = (TriggerType)context.ReadInt32(),
        };
    }

    // ---- pointer helpers ----
    private static ZonePointer<string> ReadStringPointer(ref ZoneReadContext context, bool resolve = true)
        => GenericReader.ReadStringPointer(ref context, resolve);

    private static ZonePointer<Statement> ReadStatementPointer(ref ZoneReadContext context, bool resolve = true)
        => resolve ? context.ReadInlinePointer<Statement>(ReadStatementPointerValue) : context.ReadPointer<Statement>();

    private static ZonePointer<MenuEventHandlerSet> ReadMenuEventHandlerSetPointer(ref ZoneReadContext context, bool resolve = true)
        => resolve ? context.ReadInlinePointer<MenuEventHandlerSet>(ReadMenuEventHandlerSetPointerValue) : context.ReadPointer<MenuEventHandlerSet>();

    private static ZonePointer<ItemKeyHandler> ReadItemKeyHandlerPointer(ref ZoneReadContext context, bool resolve = true)
        => resolve ? context.ReadInlinePointer<ItemKeyHandler>(ReadItemKeyHandlerPointerValue) : context.ReadPointer<ItemKeyHandler>();

    private static ZonePointer<ExpressionSupportingData> ReadExpressionSupportingDataPointer(ref ZoneReadContext context, bool resolve = true)
        => resolve ? context.ReadInlinePointer<ExpressionSupportingData>(ReadExpressionSupportingDataPointerValue) : context.ReadPointer<ExpressionSupportingData>();

    private static void ReadStatementPointerValue(ref ZoneReadContext context, ZonePointer<Statement> pointer)
        => pointer.SetResult(context.ReadPointerValue(pointer, ReadStatement));

    private static void ReadExpressionStringPointerValue(ref ZoneReadContext context, ZonePointer<ExpressionString> pointer)
        => pointer.SetResult(context.ReadPointerValue(pointer, ReadDirectExpressionString));

    private static ExpressionString ReadDirectExpressionString(ref ZoneReadContext context)
    {
        var value = context.ReadCString();
        var stringPointer = new ZonePointer<string>(-1);
        stringPointer.SetResult(value);
        return new ExpressionString { StringPtr = stringPointer };
    }

    private static void ReadExpressionSupportingDataPointerValue(ref ZoneReadContext context, ZonePointer<ExpressionSupportingData> pointer)
        => pointer.SetResult(context.ReadPointerValue(pointer, ReadExpressionSupportingData));

    private static void ReadMenuEventHandlerSetPointerValue(ref ZoneReadContext context, ZonePointer<MenuEventHandlerSet> pointer)
        => pointer.SetResult(context.ReadPointerValue(pointer, ReadMenuEventHandlerSet));

    private static void ReadMenuEventHandlerPointerValue(ref ZoneReadContext context, ZonePointer<MenuEventHandler> pointer)
        => pointer.SetResult(context.ReadPointerValue(pointer, ReadMenuEventHandler));

    private static void ReadConditionalScriptPointerValue(ref ZoneReadContext context, ZonePointer<ConditionalScript> pointer)
        => pointer.SetResult(context.ReadPointerValue(pointer, ReadConditionalScript));

    private static void ReadSetLocalVarDataPointerValue(ref ZoneReadContext context, ZonePointer<SetLocalVarData> pointer)
        => pointer.SetResult(context.ReadPointerValue(pointer, ReadSetLocalVarData));

    private static void ReadItemKeyHandlerPointerValue(ref ZoneReadContext context, ZonePointer<ItemKeyHandler> pointer)
        => pointer.SetResult(context.ReadPointerValue(pointer, ReadItemKeyHandler));

    private static void ReadItemDefPointerValue(ref ZoneReadContext context, ZonePointer<ItemDef> pointer)
        => pointer.SetResult(context.ReadPointerValue(pointer, ReadItemDef));

    private static void ReadListBoxDefPointerValue(ref ZoneReadContext context, ZonePointer<ListBoxDef> pointer)
        => pointer.SetResult(context.ReadPointerValue(pointer, ReadListBoxDef));

    private static void ReadEditFieldDefPointerValue(ref ZoneReadContext context, ZonePointer<EditFieldDef> pointer)
        => pointer.SetResult(context.ReadPointerValue(pointer, ReadEditFieldDef));

    private static void ReadMultiDefPointerValue(ref ZoneReadContext context, ZonePointer<MultiDef> pointer)
        => pointer.SetResult(context.ReadPointerValue(pointer, ReadMultiDef));

    private static void ReadNewsTickerDefPointerValue(ref ZoneReadContext context, ZonePointer<NewsTickerDef> pointer)
        => pointer.SetResult(context.ReadPointerValue(pointer, ReadNewsTickerDef));

    private static void ReadTextScrollDefPointerValue(ref ZoneReadContext context, ZonePointer<TextScrollDef> pointer)
        => pointer.SetResult(context.ReadPointerValue(pointer, ReadTextScrollDef));

    private static void ReadStaticDvarPointerValue(ref ZoneReadContext context, ZonePointer<StaticDvar> pointer)
        => pointer.SetResult(context.ReadPointerValue(pointer, ReadStaticDvar));

    // ---- array helpers ----
    private static T[] ReadArray<T>(ref ZoneReadContext context, int count, ZoneValueReader<T> reader)
    {
        if (count is < 0 or > 100_000)
            throw new InvalidDataException($"Invalid array count {count:N0} for {typeof(T).Name} at 0x{context.Position:X8}.");
        var values = new T[count];
        for (var i = 0; i < count; i++)
            values[i] = reader(ref context);
        return values;
    }

    private static ZonePointer<T>[] ReadPointerArray<T>(ref ZoneReadContext context, int count)
    {
        if (count is < 0 or > 100_000)
            throw new InvalidDataException($"Invalid pointer array count {count:N0} for {typeof(T).Name} at 0x{context.Position:X8}.");
        var pointers = new ZonePointer<T>[count];
        for (var i = 0; i < count; i++)
            pointers[i] = context.ReadPointer<T>();
        return pointers;
    }

    private static void ReadInt32Array(ref ZoneReadContext context, int[] values) => ReadInt32Array(ref context, values, values.Length);

    private static void ReadInt32Array(ref ZoneReadContext context, int[] values, int count)
    {
        if (count < 0 || count > values.Length)
            throw new InvalidDataException($"Invalid Int32 array count {count:N0} for array length {values.Length:N0} at 0x{context.Position:X8}.");
        for (var i = 0; i < count; i++)
            values[i] = context.ReadInt32();
    }
}
