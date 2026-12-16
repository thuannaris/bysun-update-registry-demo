using System.Globalization;
using System.Reflection;
using System.Text;

string version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
    .InformationalVersion;
if (args is ["--version"])
{
    Console.WriteLine(version);
    return 0;
}

if (args is ["--self-test"])
{
    if (WordCount("BYSUN  cập\nnhật\tphiên bản") != 5 || WordCount("") != 0 || WordCount("  demo  ") != 1)
        throw new InvalidOperationException("Word counting regression.");
    Console.WriteLine("PASS: 3 demo tests.");
    return 0;
}

Console.InputEncoding = Encoding.UTF8;
Console.OutputEncoding = Encoding.UTF8;
Console.WriteLine($"BYSUN Word Count {version}");
Console.WriteLine("Nhập một dòng văn bản:");
string text = Console.ReadLine() ?? "";
Console.WriteLine($"Số từ: {WordCount(text).ToString(CultureInfo.InvariantCulture)}");
return 0;

static int WordCount(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
