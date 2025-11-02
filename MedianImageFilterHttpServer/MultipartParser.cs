using System.Text;
using System.Text.RegularExpressions;

namespace MedianImageFilterHttpServer;

public class MultipartParser
{
	public Dictionary<string, string> Parameters { get; } = [];
	public Dictionary<string, byte[]> Files { get; } = [];
	public bool Success { get; private set; }

	public MultipartParser(byte[] body, string boundary)
	{
		Parse(body, boundary);
	}

	private void Parse(byte[] body, string boundary)
	{
		try
		{
			var boundaryBytes = Encoding.ASCII.GetBytes(boundary);
			var parts = SplitByteArray(body, boundaryBytes);

			foreach (var part in parts)
			{
				if (part.Length == 0) continue;

				var headerEnd = IndexOf(part, Encoding.ASCII.GetBytes("\r\n\r\n"));
				if (headerEnd == -1) continue;

				var headersBytes = part.AsSpan(0, headerEnd).ToArray();
				var headers = Encoding.UTF8.GetString(headersBytes);
				var content = part.AsSpan(headerEnd + 4).ToArray();

				if (content.Length >= 2 && content[^2] == '\r' && content[^1] == '\n')
				{
					content = content.AsSpan(0, content.Length - 2).ToArray();
				}

				var nameMatch = Regex.Match(headers, @"name=""([^""]+)""");
				if (!nameMatch.Success) continue;
				var name = nameMatch.Groups[1].Value;

				var filenameMatch = Regex.Match(headers, @"filename=""([^""]+)""");
				if (filenameMatch.Success)
				{
					Files[name] = content;
				}
				else
				{
					Parameters[name] = Encoding.UTF8.GetString(content);
				}
			}
			Success = true;
		}
		catch
		{
			Success = false;
		}
	}

	private List<byte[]> SplitByteArray(byte[] source, byte[] separator)
	{
		var parts = new List<byte[]>();
		int lastIndex = 0;
		int currentIndex;
		while ((currentIndex = IndexOf(source, separator, lastIndex)) != -1)
		{
			if (currentIndex > lastIndex)
			{
				parts.Add(source.AsSpan(lastIndex, currentIndex - lastIndex).ToArray());
			}
			lastIndex = currentIndex + separator.Length;
		}
		return parts;
	}

	private int IndexOf(byte[] source, byte[] pattern, int startIndex = 0)
	{
		for (int i = startIndex; i <= source.Length - pattern.Length; i++)
		{
			bool found = true;
			for (int j = 0; j < pattern.Length; j++)
			{
				if (source[i + j] != pattern[j])
				{
					found = false;
					break;
				}
			}
			if (found) return i;
		}
		return -1;
	}
}
