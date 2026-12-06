using System.Runtime.InteropServices;

namespace NeuroJack.Radio;

static class DataHandlerExtras
{
    [DllImport("DataHandler", CallingConvention = CallingConvention.Cdecl)]
    static extern int get_flatline_percentage(double[] data, int len, double tolerance, double[] output);

    [DllImport("DataHandler", CallingConvention = CallingConvention.Cdecl)]
    static extern int get_band_power_settings(
        int samplingRate, int applyFilter, int nfft, double lowCutoff, double highCutoff, int mains,
        int[] effective, int[] edge);

    public static double FlatPercent(double[] row, double tolerance)
    {
        if (row.Length < 8)
            return 100.0;
        try
        {
            var output = new double[1];
            int res = get_flatline_percentage(row, row.Length, tolerance, output);
            if (res != 0)
                return 100.0;
            return output[0];
        }
        catch (Exception ex)
        {
            RadioLog.Warning("neurojack", "flatline failed: " + ex.GetType().Name + " " + ex.Message);
            return 100.0;
        }
    }

    public static int MinimumSamples(int samplingRate, bool applyFilter)
    {
        try
        {
            var effective = new int[1];
            var edge = new int[1];
            int res = get_band_power_settings(samplingRate, applyFilter ? 1 : 0, 0, 0.0, 0.0, -1, effective, edge);
            if (res != 0)
            {
                RadioLog.Warning("neurojack", "band power settings status " + res);
                return -1;
            }
            return effective[0] + 2 * edge[0];
        }
        catch (Exception ex)
        {
            RadioLog.Warning("neurojack", "band power settings failed: " + ex.GetType().Name + " " + ex.Message);
            return -1;
        }
    }
}
