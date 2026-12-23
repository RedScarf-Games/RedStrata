using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using RedStrata.Core.Mathematics;
using RedStrata.World.Voxels;

namespace RedStrata.Lighting;

/// <summary>
/// Solves the light of one column as if there were nothing around it: direct sky light, the lamps in it, and what spreads from
/// both inside the column. It is reusable and can stop after any number of steps. First the cells are read, either with
/// <see cref="FillFrom"/> or with <see cref="FillLine"/>, then <see cref="Solve"/> is called until <see cref="Done"/>. One
/// thread at a time may use it.
/// </summary>
internal sealed class ColumnSolver
{
    /// <summary>Visits that finding the sky and the lamps costs; this step is not divided.</summary>
    public const int SeedVisits = 4096;

    private const int Sky = 0;
    private const int Block = 1;
    private const int LayerCells = 256;
    private const int SectionCells = 16 * LayerCells;
    private const int CellsPerVisit = 8;
    private const int UniformVisits = 32;

    private readonly int _sectionCount;
    private readonly int _height;

    // Cells are indexed y << 8 | z << 4 | x with y from the bottom of the world. Properties: opacity | emission << 4.
    private readonly byte[] _props;
    private readonly byte[] _light;
    private readonly bool[] _clear; // sections without opacity
    private readonly bool[] _lamps; // sections with emission
    private readonly int[] _top = new int[LayerCells]; // highest cell with opacity, or -1
    private readonly CellInfo[] _cells = new CellInfo[SectionCells];

    // Ring of index << 1 | channel. No cell is in it twice per channel, so it holds at most twice the number of cells.
    private readonly ulong[] _queued;
    private int[] _queue = new int[4096];
    private int _head;
    private int _count;

    private int _filledSections;
    private int _filledLines;
    private bool _seeded;

    public ColumnSolver(int sectionCount)
    {
        _sectionCount = sectionCount;
        _height = sectionCount * 16;
        _props = new byte[_height * LayerCells];
        _light = new byte[_props.Length];
        _queued = new ulong[(2 * _props.Length) >> 6];
        _clear = new bool[sectionCount];
        _lamps = new bool[sectionCount];
    }

    /// <summary>Upper limit of <see cref="Bytes"/>.</summary>
    public static long MaxBytes(int sectionCount)
    {
        long cells = (long)sectionCount * SectionCells;
        return FixedBytes(cells) + (sizeof(int) * (long)BitOperations.RoundUpToPowerOf2((ulong)(2 * cells)));
    }

    /// <summary>Memory it has now.</summary>
    public long Bytes => FixedBytes(_props.Length) + (sizeof(int) * (long)_queue.Length);

    /// <summary>All cells are read.</summary>
    public bool Filled => _filledSections == _sectionCount;

    /// <summary>The light is solved.</summary>
    public bool Done => _seeded && _count == 0;

    /// <summary>Forgets everything and starts with a new column.</summary>
    public void Begin()
    {
        if (_count > 0)
        {
            Array.Clear(_queued); // stopped in the middle
        }

        (_head, _count, _filledSections, _filledLines, _seeded) = (0, 0, 0, 0, false);
    }

    /// <summary>Reads captured cells, whole sections at a time. Returns the visits used.</summary>
    public int FillFrom(ColumnCells cells, LightPropsResolver props, int maxVisits)
    {
        int visits = 0;
        while (visits < maxVisits && _filledSections < _sectionCount)
        {
            int section = _filledSections;
            Span<byte> target = _props.AsSpan(section * SectionCells, SectionCells);
            if (cells.TryGetUniform(section, out CellInfo uniform))
            {
                target.Fill(Resolve(props, in uniform));
                visits += UniformVisits;
            }
            else
            {
                cells.ReadSection(section, _cells);
                CellInfo last = _cells[0];
                byte value = Resolve(props, in last);
                for (int i = 0; i < target.Length; i++)
                {
                    ref readonly CellInfo cell = ref _cells[i];
                    if (cell != last)
                    {
                        last = cell;
                        value = Resolve(props, in last);
                    }

                    target[i] = value;
                }

                visits += SectionCells / CellsPerVisit;
            }

            Describe(section);
            _filledSections++;
        }

        return visits;
    }

    /// <summary>Reads the next of the 256 vertical lines from the world, on its own thread. Returns the visits used.</summary>
    public int FillLine(IVoxelQuery world, LightPropsResolver props, int cx, int cz, int minY)
    {
        int line = _filledLines;
        int x = (cx << 4) + (line & 15), z = (cz << 4) + (line >> 4);
        CellInfo last = default;
        byte value = 0;
        for (int y = 0; y < _height; y++)
        {
            CellInfo cell = world.Cell(new Int3(x, minY + y, z));
            if (y == 0 || cell != last)
            {
                last = cell;
                value = Resolve(props, in last);
            }

            _props[(y << 8) | line] = value;
        }

        if (++_filledLines == LayerCells)
        {
            for (int section = 0; section < _sectionCount; section++)
            {
                Describe(section);
            }

            _filledSections = _sectionCount;
        }

        return _height;
    }

    /// <summary>Solves the light of the filled column. Returns the visits used.</summary>
    public int Solve(int maxVisits)
    {
        int visits = 0;
        if (!_seeded && maxVisits > 0)
        {
            SeedSky();
            SeedLamps();
            _seeded = true;
            visits = SeedVisits;
        }

        while (_count > 0 && visits < maxVisits)
        {
            Step();
            visits++;
        }

        return visits;
    }

    /// <summary>The light of a section, indexed <c>y &lt;&lt; 8 | z &lt;&lt; 4 | x</c>, sky in the low nibble.</summary>
    public ReadOnlySpan<byte> Section(int section) => _light.AsSpan(section * SectionCells, SectionCells);

    /// <summary>Opacity of a cell as it was read; the index counts from the bottom of the world.</summary>
    public int OpacityAt(int index) => _props[index] & 15;

    private static long FixedBytes(long cells) => (2 * cells) + (cells / 4) + (SectionCells * (long)Unsafe.SizeOf<CellInfo>());

    private static byte Resolve(LightPropsResolver props, in CellInfo cell)
    {
        LightProps p = LightProps.Of(props, in cell);
        return (byte)(p.Opacity | (p.Emission << 4));
    }

    private void Describe(int section)
    {
        ReadOnlySpan<byte> props = _props.AsSpan(section * SectionCells, SectionCells);
        if (!props.ContainsAnyExcept((byte)0))
        {
            (_clear[section], _lamps[section]) = (true, false);
            return;
        }

        int all = 0;
        foreach (byte p in props)
        {
            all |= p;
        }

        (_clear[section], _lamps[section]) = ((all & 15) == 0, all > 15);
    }

    /// <summary>Lights everything above the first cell with opacity, and queues what is next to darker cells.</summary>
    private void SeedSky()
    {
        Array.Clear(_light);
        Array.Fill(_top, -1);
        int open = LayerCells;
        for (int section = _sectionCount - 1; section >= 0 && open > 0; section--)
        {
            if (open == LayerCells && _clear[section])
            {
                _light.AsSpan(section * SectionCells, SectionCells).Fill(15);
                continue;
            }

            for (int y = (section * 16) + 15; y >= section * 16; y--)
            {
                ReadOnlySpan<byte> props = _props.AsSpan(y << 8, LayerCells);
                Span<byte> light = _light.AsSpan(y << 8, LayerCells);
                for (int i = 0; i < _top.Length; i++)
                {
                    if (_top[i] < 0)
                    {
                        if ((props[i] & 15) == 0)
                        {
                            light[i] = 15;
                        }
                        else
                        {
                            _top[i] = y;
                            open--;
                        }
                    }
                }
            }
        }

        for (int i = 0; i < _top.Length; i++)
        {
            int x = i & 15, z = i >> 4;
            int highest = _top[i] + 1;
            highest = x > 0 ? Math.Max(highest, _top[i - 1]) : highest;
            highest = x < 15 ? Math.Max(highest, _top[i + 1]) : highest;
            highest = z > 0 ? Math.Max(highest, _top[i - 16]) : highest;
            highest = z < 15 ? Math.Max(highest, _top[i + 16]) : highest;
            highest = Math.Min(highest, _height - 1);
            for (int y = _top[i] + 1; y <= highest; y++)
            {
                Push((y << 8) | i, Sky);
            }
        }
    }

    private void SeedLamps()
    {
        for (int section = 0; section < _sectionCount; section++)
        {
            if (!_lamps[section])
            {
                continue;
            }

            for (int i = section * SectionCells; i < (section + 1) * SectionCells; i++)
            {
                int emission = _props[i] >> 4;
                if (emission > 0)
                {
                    _light[i] = (byte)(_light[i] | (emission << 4));
                    Push(i, Block);
                }
            }
        }
    }

    private void Push(int index, int channel)
    {
        int entry = (index << 1) | channel;
        ref ulong bits = ref _queued[entry >> 6];
        ulong bit = 1UL << (entry & 63);
        if ((bits & bit) != 0)
        {
            return; // it reads the level when its turn comes
        }

        bits |= bit;
        if (_count == _queue.Length)
        {
            var larger = new int[2 * _count];
            _queue.AsSpan(_head).CopyTo(larger);
            _queue.AsSpan(0, _head).CopyTo(larger.AsSpan(_count - _head));
            _queue = larger;
            _head = 0;
        }

        _queue[(_head + _count) & (_queue.Length - 1)] = entry;
        _count++;
    }

    private void Step()
    {
        int entry = _queue[_head];
        _head = (_head + 1) & (_queue.Length - 1);
        _count--;
        _queued[entry >> 6] &= ~(1UL << (entry & 63));

        int index = entry >> 1, channel = entry & 1;
        int level = channel == Sky ? _light[index] & 15 : _light[index] >> 4;
        if (level <= 1)
        {
            return;
        }

        int x = index & 15, z = (index >> 4) & 15;
        if (x < 15) Spread(index + 1, channel, level - 1, level);
        if (x > 0) Spread(index - 1, channel, level - 1, level);
        if (z < 15) Spread(index + 16, channel, level - 1, level);
        if (z > 0) Spread(index - 16, channel, level - 1, level);
        if (index + LayerCells < _light.Length) Spread(index + LayerCells, channel, level - 1, level);
        if (index >= LayerCells) Spread(index - LayerCells, channel, channel == Sky && level == 15 ? 15 : level - 1, level);
    }

    /// <summary>Raises a neighbour.</summary>
    /// <param name="index">The neighbour.</param>
    /// <param name="channel">Sky or block light.</param>
    /// <param name="clear">Its level if it has no opacity.</param>
    /// <param name="level">The level next to it.</param>
    private void Spread(int index, int channel, int clear, int level)
    {
        byte old = _light[index];
        int current = channel == Sky ? old & 15 : old >> 4;
        if (clear <= current)
        {
            return;
        }

        int opacity = _props[index] & 15;
        int next = opacity == 0 ? clear : level - opacity;
        if (next > current)
        {
            _light[index] = channel == Sky ? (byte)((old & 0xF0) | next) : (byte)((old & 0x0F) | (next << 4));
            Push(index, channel);
        }
    }
}
