namespace MedianImageFilterHttpServer;

internal class Program
{
    static async Task Main(string[] args)
    {
		var certPath = "server.pfx";
		var certPassword = "password"; 

		if (!File.Exists(certPath))
		{
			Console.WriteLine($"Certificate not found at: {Path.GetFullPath(certPath)}");
			Console.WriteLine("Please generate the certificate using OpenSSL and place it in the correct directory.");
			return;
		}

		var server = new HttpServer("127.0.0.1", 44300, certPath, certPassword);
		await server.StartAsync();
	}
}
