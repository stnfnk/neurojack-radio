namespace NeuroJack.Radio;

sealed class SampleRing
{
    double[][] _rows = Array.Empty<double[]>();
    int _capacity;
    int _count;
    int _head;

    public int Count => _count;

    public void Append(double[,] chunk, int capacity)
    {
        int rows = chunk.GetLength(0);
        int cols = chunk.GetLength(1);
        if (rows == 0 || cols == 0 || capacity < 1)
            return;
        if (_rows.Length != rows || _capacity != capacity)
        {
            _rows = new double[rows][];
            for (int r = 0; r < rows; r++)
                _rows[r] = new double[capacity];
            _capacity = capacity;
            _count = 0;
            _head = 0;
        }
        int start = cols > _capacity ? cols - _capacity : 0;
        if (start > 0)
        {
            _head = 0;
            _count = 0;
        }
        for (int c = start; c < cols; c++)
        {
            int dest;
            if (_count == _capacity)
            {
                dest = _head;
                _head++;
                if (_head == _capacity)
                    _head = 0;
            }
            else
            {
                dest = _head + _count;
                if (dest >= _capacity)
                    dest -= _capacity;
                _count++;
            }
            for (int r = 0; r < rows; r++)
                _rows[r][dest] = chunk[r, c];
        }
    }

    public double[] Channel(int index, int maxSamples = int.MaxValue)
    {
        if ((uint)index >= (uint)_rows.Length || _count == 0 || maxSamples <= 0)
            return Array.Empty<double>();
        int take = Math.Min(_count, maxSamples);
        var row = new double[take];
        var source = _rows[index];
        int cursor = _head + (_count - take);
        if (cursor >= _capacity)
            cursor -= _capacity;
        for (int i = 0; i < take; i++)
        {
            row[i] = source[cursor];
            cursor++;
            if (cursor == _capacity)
                cursor = 0;
        }
        return row;
    }

    public double Latest(int index)
    {
        if ((uint)index >= (uint)_rows.Length || _count == 0)
            return double.NaN;
        int last = _head + _count - 1;
        if (last >= _capacity)
            last -= _capacity;
        return _rows[index][last];
    }
}
