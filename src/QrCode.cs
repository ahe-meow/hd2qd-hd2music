using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using QRCoder;

namespace Hd2Qd.HD2Music;

public static class QrCode
{
	public static string MakeMatrix(string text)
	{
		using (var generator = new QRCodeGenerator())
		using (QRCodeData data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M))
		{
			List<BitArray> modules = data.ModuleMatrix;
			int count = modules.Count;
			if (count < 9)
			{
				throw new InvalidOperationException("QR matrix too small");
			}
			const int quietZone = 4;
			var matrix = new StringBuilder(count * count);
			for (int i = quietZone; i < count - quietZone; i++)
			{
				BitArray row = modules[i];
				if (matrix.Length > 0)
				{
					matrix.Append('/');
				}
				for (int j = quietZone; j < row.Length - quietZone; j++)
				{
					matrix.Append(row[j] ? '1' : '0');
				}
			}
			return matrix.ToString();
		}
	}
}
