using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace MedianImageFilterHttpServer;

public class HttpServer(string ipAddress, int port, string certificatePath, string certificatePassword)
{
	private readonly TcpListener _listener = new(IPAddress.Parse(ipAddress), port);
	private readonly X509Certificate2 _certificate = new X509Certificate2(certificatePath, certificatePassword);

	public async Task StartAsync()
	{
		_listener.Start();
		Console.WriteLine($"Server started. Listening on https://localhost:{((IPEndPoint)_listener.LocalEndpoint).Port}/");

		while (true)
		{
			var tcpClient = await _listener.AcceptTcpClientAsync();
			Console.WriteLine("Client connected.");

			ThreadPool.QueueUserWorkItem(async _ => await ProcessClientAsync(tcpClient));
		}
	}

	private async Task ProcessClientAsync(TcpClient tcpClient)
	{
		using var sslStream = new SslStream(tcpClient.GetStream(), false);

		try
		{
			await sslStream.AuthenticateAsServerAsync(_certificate, clientCertificateRequired: false, SslProtocols.Tls12, checkCertificateRevocation: true);
			Console.WriteLine("TLS handshake successful.");

			var requestBuffer = new byte[4096];
			var bytesRead = await sslStream.ReadAsync(requestBuffer);
			var requestData = Encoding.UTF8.GetString(requestBuffer, 0, bytesRead);

			var requestLines = requestData.Split(["\r\n"], StringSplitOptions.None);
			var requestLine = requestLines[0];
			var parts = requestLine.Split(' ');
			var httpMethod = parts[0];
			var url = parts[1];

			Console.WriteLine($"Request: {httpMethod} {url}");

			if (httpMethod == "GET" && url == "/")
			{
				await HandleGetRequestAsync(sslStream);
			}
			else if (httpMethod == "POST" && url == "/")
			{
				await HandlePostRequestAsync(sslStream, requestBuffer, bytesRead);
			}
			else
			{
				await SendNotFoundResponseAsync(sslStream);
			}
		}
		catch (Exception ex)
		{
			Console.WriteLine($"Error: {ex.Message}");
		}
		finally
		{
			sslStream.Close();
			tcpClient.Close();
			Console.WriteLine("Client disconnected.");
		}
	}

	private async Task HandleGetRequestAsync(SslStream stream)
	{
		string htmlContent = @"
		<!DOCTYPE html>
		<html lang=""ru"">
		<head>
			<meta charset=""UTF-8"">
			<title>Медианный фильтр</title>
			<style>
				body { font-family: sans-serif; max-width: 600px; margin: 40px auto; padding: 20px; border: 1px solid #ccc; border-radius: 8px; }
				form { display: flex; flex-direction: column; gap: 15px; }
				input, label { font-size: 16px; }
			</style>
		</head>
		<body>
			<h1>Загрузите изображение для медианной фильтрации</h1>
			<form action=""/"" method=""post"" enctype=""multipart/form-data"">
				<label for=""imageFile"">Выберите изображение:</label>
				<input type=""file"" id=""imageFile"" name=""imageFile"" accept=""image/*"" required>
        
				<label for=""windowSize"">Размер окна (нечетное, >=3):</label>
				<input type=""number"" id=""windowSize"" name=""windowSize"" value=""3"" min=""3"" step=""2"" required>
        
				<input type=""submit"" value=""Применить фильтр"">
			</form>
		</body>
		</html>";

		var response = new StringBuilder();
		response.Append("HTTP/1.1 200 OK\r\n");
		response.Append("Content-Type: text/html; charset=utf-8\r\n");
		response.Append($"Content-Length: {Encoding.UTF8.GetByteCount(htmlContent)}\r\n");
		response.Append("Connection: close\r\n");
		response.Append("\r\n");
		response.Append(htmlContent);

		byte[] responseBytes = Encoding.UTF8.GetBytes(response.ToString());
		await stream.WriteAsync(responseBytes);
	}

	private async Task HandlePostRequestAsync(SslStream stream, byte[] initialBuffer, int initialBytesRead)
	{
		string headersStr = Encoding.ASCII.GetString(initialBuffer, 0, initialBytesRead);
		var contentLengthMatch = Regex.Match(headersStr, @"Content-Length: (\d+)");
		var contentTypeMatch = Regex.Match(headersStr, @"boundary=(.+)$", RegexOptions.Multiline);

		if (!contentLengthMatch.Success || !contentTypeMatch.Success)
		{
			await SendBadRequestResponseAsync(stream, "Missing Content-Length or boundary");
			return;
		}

		int contentLength = int.Parse(contentLengthMatch.Groups[1].Value);
		string boundary = "--" + contentTypeMatch.Groups[1].Value.Trim();

		int headerEndIndex = headersStr.IndexOf("\r\n\r\n");
		if (headerEndIndex == -1)
		{
			await SendBadRequestResponseAsync(stream, "Invalid headers");
			return;
		}

		int bodyStartIndex = headerEndIndex + 4;
		int initialBodyLength = initialBytesRead - bodyStartIndex;

		var bodyBuffer = new byte[contentLength];
		Array.Copy(initialBuffer, bodyStartIndex, bodyBuffer, 0, initialBodyLength);
		int totalBytesRead = initialBodyLength;
		while (totalBytesRead < contentLength)
		{
			int bytesRead = await stream.ReadAsync(bodyBuffer.AsMemory(totalBytesRead, contentLength - totalBytesRead));
			if (bytesRead == 0) break;
			totalBytesRead += bytesRead;
		}

		var parser = new MultipartParser(bodyBuffer, boundary);
		if (!parser.Success)
		{
			await SendBadRequestResponseAsync(stream, "Failed to parse multipart form data.");
			return;
		}

		if (!parser.Files.TryGetValue("imageFile", out byte[]? fileData) || 
			!parser.Parameters.TryGetValue("windowSize", out string? value))
		{
			await SendBadRequestResponseAsync(stream, "Missing imageFile or windowSize form fields.");
			return;
		}

		int windowSize = int.Parse(value);

		if (windowSize < 3 || windowSize % 2 == 0)
		{
			await SendBadRequestResponseAsync(stream, "Window size must be an odd number >= 3.");
			return;
		}

		try
		{
			byte[] processedImageBytes = ApplyMedianFilter(fileData, windowSize);

			var response = new StringBuilder();
			response.Append("HTTP/1.1 200 OK\r\n");
			response.Append("Content-Type: image/png\r\n");
			response.Append($"Content-Length: {processedImageBytes.Length}\r\n");
			response.Append("Content-Disposition: attachment; filename=\"filtered_image.png\"\r\n");
			response.Append("Connection: close\r\n");
			response.Append("\r\n");

			byte[] headerBytes = Encoding.ASCII.GetBytes(response.ToString());
			await stream.WriteAsync(headerBytes);
			await stream.WriteAsync(processedImageBytes);
		}
		catch (Exception ex)
		{
			Console.WriteLine($"Image processing error: {ex.Message}");
			await SendErrorResponseAsync(stream, $"Image processing error: {ex.Message}");
		}
	}

	private byte[] ApplyMedianFilter(byte[] imageData, int size)
	{
		using var image = Image.Load<Rgba32>(imageData);

		var processedImage = image.Clone();

		int halfSize = size / 2;

		image.ProcessPixelRows(accessor =>
		{
			for (int y = halfSize; y < image.Height - halfSize; y++)
			{
				var pixelRow = accessor.GetRowSpan(y);
				for (int x = halfSize; x < image.Width - halfSize; x++)
				{
					var red = new List<byte>();
					var green = new List<byte>();
					var blue = new List<byte>();

					for (int filterY = -halfSize; filterY <= halfSize; filterY++)
					{
						for (int filterX = -halfSize; filterX <= halfSize; filterX++)
						{
							var neighborPixel = image[x + filterX, y + filterY];
							red.Add(neighborPixel.R);
							green.Add(neighborPixel.G);
							blue.Add(neighborPixel.B);
						}
					}

					red.Sort();
					green.Sort();
					blue.Sort();

					var medianRed = red[red.Count / 2];
					var medianGreen = green[green.Count / 2];
					var medianBlue = blue[blue.Count / 2];

					processedImage[x, y] = new Rgba32(medianRed, medianGreen, medianBlue, image[x, y].A);
				}
			}
		});

		using var ms = new MemoryStream();
		processedImage.SaveAsPng(ms);
		return ms.ToArray();
	}

	private async Task SendErrorResponseAsync(SslStream stream, string message)
	{
		string content = $"<h1>500 Internal Server Error</h1><p>{message}</p>";
		var response = new StringBuilder();
		response.Append("HTTP/1.1 500 Internal Server Error\r\n");
		response.Append("Content-Type: text/html\r\n");
		response.Append($"Content-Length: {Encoding.UTF8.GetByteCount(content)}\r\n");
		response.Append("Connection: close\r\n");
		response.Append("\r\n");
		response.Append(content);

		byte[] responseBytes = Encoding.UTF8.GetBytes(response.ToString());
		await stream.WriteAsync(responseBytes);
	}

	private async Task SendBadRequestResponseAsync(SslStream stream, string message)
	{
		string content = $"<h1>400 Bad Request</h1><p>{message}</p>";
		var response = new StringBuilder();
		response.Append("HTTP/1.1 400 Bad Request\r\n");
		response.Append("Content-Type: text/html\r\n");
		response.Append($"Content-Length: {Encoding.UTF8.GetByteCount(content)}\r\n");
		response.Append("Connection: close\r\n");
		response.Append("\r\n");
		response.Append(content);

		byte[] responseBytes = Encoding.UTF8.GetBytes(response.ToString());
		await stream.WriteAsync(responseBytes);
	}

	private async Task SendNotFoundResponseAsync(SslStream stream)
	{
		string content = "<h1>404 Not Found</h1>";
		var response = new StringBuilder();
		response.Append("HTTP/1.1 404 Not Found\r\n");
		response.Append("Content-Type: text/html\r\n");
		response.Append($"Content-Length: {Encoding.UTF8.GetByteCount(content)}\r\n");
		response.Append("Connection: close\r\n");
		response.Append("\r\n");
		response.Append(content);

		byte[] responseBytes = Encoding.UTF8.GetBytes(response.ToString());
		await stream.WriteAsync(responseBytes);
	}
}
