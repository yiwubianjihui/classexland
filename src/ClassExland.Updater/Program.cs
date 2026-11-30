using System.Text.Json;

namespace ClassExland.Updater;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length != 2 || args[0] != "--request")
        {
            Console.Error.WriteLine("Usage: ClassExland.Updater --request <request.json>");
            return 2;
        }
        try
        {
            var request = JsonSerializer.Deserialize<UpdaterRequest>(File.ReadAllText(args[1]))
                ?? throw new InvalidDataException("更新请求无效。");
            var result = new UpdateDirectorySwitcher().Execute(request);
            Console.WriteLine(result.Message);
            return result.Success ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }
}
