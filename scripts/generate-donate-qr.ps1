$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$docsDir = Join-Path $root "docs/donate"
$pagePath = Join-Path $docsDir "index.html"
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)

$qrCodeSource = @'
using System;
using System.Collections.Generic;
using System.Text;

public static class RosterithmQrCode
{
    private static readonly int[] TotalDataCodewords = { 0, 16, 28, 44, 64, 86, 108, 124, 154, 182, 216 };
    private static readonly int[] EccPerBlock = { 0, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26 };
    private static readonly int[] Group1Blocks = { 0, 1, 1, 1, 2, 2, 4, 4, 2, 3, 4 };
    private static readonly int[] Group1Data = { 0, 16, 28, 44, 32, 43, 27, 31, 38, 36, 43 };
    private static readonly int[] Group2Blocks = { 0, 0, 0, 0, 0, 0, 0, 0, 2, 2, 1 };
    private static readonly int[] Group2Data = { 0, 0, 0, 0, 0, 0, 0, 0, 39, 37, 44 };

    private static readonly int[][] AlignmentPositions =
    {
        new int[] { },
        new int[] { },
        new int[] { 6, 18 },
        new int[] { 6, 22 },
        new int[] { 6, 26 },
        new int[] { 6, 30 },
        new int[] { 6, 34 },
        new int[] { 6, 22, 38 },
        new int[] { 6, 24, 42 },
        new int[] { 6, 26, 46 },
        new int[] { 6, 28, 50 }
    };

    public static string GenerateSvg(string text, int width, int margin)
    {
        if (text == null)
        {
            throw new ArgumentNullException("text");
        }

        byte[] data = Encoding.UTF8.GetBytes(text);
        int version = ChooseVersion(data.Length);
        if (version == 0)
        {
            throw new ArgumentException("Text is too long for supported QR versions 1-10.");
        }

        byte[] codewords = BuildCodewords(data, version);
        bool[,] modules = BuildMatrix(codewords, version);
        return RenderSvg(modules, version, width, margin);
    }

    private static int ChooseVersion(int byteLength)
    {
        for (int version = 1; version <= 10; version++)
        {
            int countBits = version <= 9 ? 8 : 16;
            int capacityBits = TotalDataCodewords[version] * 8;
            int neededBits = 4 + countBits + byteLength * 8;
            if (neededBits <= capacityBits)
            {
                return version;
            }
        }

        return 0;
    }

    private static byte[] BuildCodewords(byte[] data, int version)
    {
        int capacity = TotalDataCodewords[version];
        List<int> bits = new List<int>();
        AddBits(bits, 0x4, 4);
        AddBits(bits, data.Length, version <= 9 ? 8 : 16);
        for (int i = 0; i < data.Length; i++)
        {
            AddBits(bits, data[i], 8);
        }

        int capacityBits = capacity * 8;
        int terminator = Math.Min(4, capacityBits - bits.Count);
        for (int i = 0; i < terminator; i++)
        {
            bits.Add(0);
        }

        while (bits.Count % 8 != 0)
        {
            bits.Add(0);
        }

        List<byte> dataCodewords = new List<byte>();
        for (int i = 0; i < bits.Count; i += 8)
        {
            int value = 0;
            for (int j = 0; j < 8; j++)
            {
                value = (value << 1) | bits[i + j];
            }

            dataCodewords.Add((byte)value);
        }

        byte[] padBytes = { 0xEC, 0x11 };
        int padIndex = 0;
        while (dataCodewords.Count < capacity)
        {
            dataCodewords.Add(padBytes[padIndex % 2]);
            padIndex++;
        }

        int group1Blocks = Group1Blocks[version];
        int group1Data = Group1Data[version];
        int group2Blocks = Group2Blocks[version];
        int group2Data = Group2Data[version];
        int eccPerBlock = EccPerBlock[version];
        int blockCount = group1Blocks + group2Blocks;

        byte[][] dataBlocks = new byte[blockCount][];
        byte[][] eccBlocks = new byte[blockCount][];
        int offset = 0;
        for (int block = 0; block < blockCount; block++)
        {
            int blockLength = block < group1Blocks ? group1Data : group2Data;
            dataBlocks[block] = new byte[blockLength];
            Array.Copy(dataCodewords.ToArray(), offset, dataBlocks[block], 0, blockLength);
            offset += blockLength;
            eccBlocks[block] = ComputeEcc(dataBlocks[block], eccPerBlock);
        }

        List<byte> result = new List<byte>();
        int maxDataLength = Math.Max(group1Data, group2Data);
        for (int i = 0; i < maxDataLength; i++)
        {
            for (int block = 0; block < blockCount; block++)
            {
                if (i < dataBlocks[block].Length)
                {
                    result.Add(dataBlocks[block][i]);
                }
            }
        }

        for (int i = 0; i < eccPerBlock; i++)
        {
            for (int block = 0; block < blockCount; block++)
            {
                result.Add(eccBlocks[block][i]);
            }
        }

        return result.ToArray();
    }

    private static void AddBits(List<int> bits, int value, int count)
    {
        for (int i = count - 1; i >= 0; i--)
        {
            bits.Add((value >> i) & 1);
        }
    }

    private static byte[] ComputeEcc(byte[] data, int degree)
    {
        byte[] generator = BuildGenerator(degree);
        int[] work = new int[data.Length + degree];
        for (int i = 0; i < data.Length; i++)
        {
            work[degree + (data.Length - 1 - i)] = data[i];
        }

        for (int i = work.Length - 1; i >= degree; i--)
        {
            int coefficient = work[i];
            if (coefficient == 0)
            {
                continue;
            }

            int shift = i - degree;
            for (int j = 0; j <= degree; j++)
            {
                work[shift + j] ^= GfMul((byte)coefficient, generator[j]);
            }
        }

        byte[] ecc = new byte[degree];
        for (int i = 0; i < degree; i++)
        {
            ecc[i] = (byte)work[degree - 1 - i];
        }

        return ecc;
    }

    private static byte[] BuildGenerator(int degree)
    {
        byte[] polynomial = new byte[degree + 1];
        polynomial[0] = 1;
        int length = 1;
        byte root = 1;

        for (int i = 0; i < degree; i++)
        {
            byte[] next = new byte[length + 1];
            for (int j = 0; j < length; j++)
            {
                next[j] ^= GfMul(polynomial[j], root);
                next[j + 1] ^= polynomial[j];
            }

            polynomial = next;
            length++;
            root = GfMul(root, 2);
        }

        return polynomial;
    }

    private static byte GfMul(byte x, byte y)
    {
        int a = x;
        int b = y;
        int result = 0;
        while (b > 0)
        {
            if ((b & 1) != 0)
            {
                result ^= a;
            }

            a <<= 1;
            if ((a & 0x100) != 0)
            {
                a ^= 0x11D;
            }

            b >>= 1;
        }

        return (byte)result;
    }

    private static bool[,] BuildMatrix(byte[] codewords, int version)
    {
        int size = 17 + 4 * version;
        bool[,] modules = new bool[size, size];
        bool[,] isFunction = new bool[size, size];

        DrawFinder(modules, isFunction, 0, 0, size);
        DrawFinder(modules, isFunction, size - 7, 0, size);
        DrawFinder(modules, isFunction, 0, size - 7, size);

        for (int i = 8; i <= size - 9; i++)
        {
            SetFunction(modules, isFunction, 6, i, (i % 2) == 0);
            SetFunction(modules, isFunction, i, 6, (i % 2) == 0);
        }

        int[] positions = AlignmentPositions[version];
        for (int row = 0; row < positions.Length; row++)
        {
            for (int col = 0; col < positions.Length; col++)
            {
                if ((row == 0 && col == 0) || (row == 0 && col == positions.Length - 1) || (row == positions.Length - 1 && col == 0))
                {
                    continue;
                }

                DrawAlignment(modules, isFunction, positions[col], positions[row], size);
            }
        }

        ReserveFormatInfo(modules, isFunction, size);
        if (version >= 7)
        {
            DrawVersionInfo(modules, isFunction, version, size);
        }

        List<bool> dataBits = new List<bool>();
        for (int i = 0; i < codewords.Length; i++)
        {
            for (int bit = 7; bit >= 0; bit--)
            {
                dataBits.Add(((codewords[i] >> bit) & 1) != 0);
            }
        }

        int dataIndex = 0;
        for (int right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6)
            {
                right = 5;
            }

            bool upward = ((right + 1) & 2) == 0;
            for (int vertical = 0; vertical < size; vertical++)
            {
                for (int columnOffset = 0; columnOffset < 2; columnOffset++)
                {
                    int x = right - columnOffset;
                    int y = upward ? size - 1 - vertical : vertical;
                    if (!isFunction[y, x])
                    {
                        bool bit = false;
                        if (dataIndex < dataBits.Count)
                        {
                            bit = dataBits[dataIndex];
                            dataIndex++;
                        }

                        modules[y, x] = bit;
                    }
                }
            }
        }

        int bestMask = 0;
        int bestPenalty = int.MaxValue;
        bool[,] bestModules = null;
        for (int mask = 0; mask < 8; mask++)
        {
            bool[,] candidate = (bool[,])modules.Clone();
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    if (!isFunction[y, x] && MaskBit(mask, x, y))
                    {
                        candidate[y, x] = !candidate[y, x];
                    }
                }
            }

            WriteFormatInfo(candidate, size, mask);
            int penalty = ComputePenalty(candidate, size);
            if (penalty < bestPenalty)
            {
                bestPenalty = penalty;
                bestMask = mask;
                bestModules = candidate;
            }
        }

        return bestModules;
    }

    private static void DrawFinder(bool[,] modules, bool[,] isFunction, int left, int top, int size)
    {
        for (int dy = -1; dy <= 7; dy++)
        {
            for (int dx = -1; dx <= 7; dx++)
            {
                int x = left + dx;
                int y = top + dy;
                if (x < 0 || x >= size || y < 0 || y >= size)
                {
                    continue;
                }

                bool dark;
                if (dx >= 0 && dx <= 6 && dy >= 0 && dy <= 6)
                {
                    dark = (dx == 0 || dx == 6 || dy == 0 || dy == 6) || (dx >= 2 && dx <= 4 && dy >= 2 && dy <= 4);
                }
                else
                {
                    dark = false;
                }

                SetFunction(modules, isFunction, x, y, dark);
            }
        }
    }

    private static void DrawAlignment(bool[,] modules, bool[,] isFunction, int centerX, int centerY, int size)
    {
        for (int dy = -2; dy <= 2; dy++)
        {
            for (int dx = -2; dx <= 2; dx++)
            {
                int distance = Math.Max(Math.Abs(dx), Math.Abs(dy));
                bool dark = distance == 2 || distance == 0;
                SetFunction(modules, isFunction, centerX + dx, centerY + dy, dark);
            }
        }
    }

    private static void ReserveFormatInfo(bool[,] modules, bool[,] isFunction, int size)
    {
        for (int i = 0; i <= 5; i++)
        {
            SetFunction(modules, isFunction, 8, i, false);
        }

        SetFunction(modules, isFunction, 8, 7, false);
        SetFunction(modules, isFunction, 8, 8, false);
        SetFunction(modules, isFunction, 7, 8, false);
        for (int i = 9; i < 15; i++)
        {
            SetFunction(modules, isFunction, 14 - i, 8, false);
        }

        for (int i = 0; i < 8; i++)
        {
            SetFunction(modules, isFunction, size - 1 - i, 8, false);
        }

        for (int i = 8; i < 15; i++)
        {
            SetFunction(modules, isFunction, 8, size - 15 + i, false);
        }

        SetFunction(modules, isFunction, 8, size - 8, true);
    }

    private static void DrawVersionInfo(bool[,] modules, bool[,] isFunction, int version, int size)
    {
        int remainder = version;
        for (int i = 0; i < 12; i++)
        {
            remainder = (remainder << 1) ^ (((remainder >> 11) & 1) * 0x1F25);
        }

        int bits = (version << 12) | remainder;
        for (int i = 0; i < 18; i++)
        {
            bool bit = ((bits >> i) & 1) != 0;
            int a = size - 11 + (i % 3);
            int b = i / 3;
            SetFunction(modules, isFunction, a, b, bit);
            SetFunction(modules, isFunction, b, a, bit);
        }
    }

    private static void WriteFormatInfo(bool[,] modules, int size, int mask)
    {
        int bits = GetFormatBits(mask);
        for (int i = 0; i <= 5; i++)
        {
            modules[i, 8] = ((bits >> i) & 1) != 0;
        }

        modules[7, 8] = ((bits >> 6) & 1) != 0;
        modules[8, 8] = ((bits >> 7) & 1) != 0;
        modules[8, 7] = ((bits >> 8) & 1) != 0;
        for (int i = 9; i < 15; i++)
        {
            modules[8, 14 - i] = ((bits >> i) & 1) != 0;
        }

        for (int i = 0; i < 8; i++)
        {
            modules[8, size - 1 - i] = ((bits >> i) & 1) != 0;
        }

        for (int i = 8; i < 15; i++)
        {
            modules[size - 15 + i, 8] = ((bits >> i) & 1) != 0;
        }

        modules[size - 8, 8] = true;
    }

    private static int GetFormatBits(int mask)
    {
        int data = mask;
        int remainder = data << 10;
        for (int i = 14; i >= 10; i--)
        {
            if (((remainder >> i) & 1) != 0)
            {
                remainder ^= 0x537 << (i - 10);
            }
        }

        return ((data << 10) | (remainder & 0x3FF)) ^ 0x5412;
    }

    private static bool MaskBit(int mask, int x, int y)
    {
        switch (mask)
        {
            case 0:
                return ((y + x) & 1) == 0;
            case 1:
                return (y & 1) == 0;
            case 2:
                return x % 3 == 0;
            case 3:
                return (y + x) % 3 == 0;
            case 4:
                return ((y / 2) + (x / 3)) % 2 == 0;
            case 5:
                return (((x * y) & 1) + ((x * y) % 3)) == 0;
            case 6:
                return ((((x * y) & 1) + ((x * y) % 3)) % 2) == 0;
            case 7:
                return ((((x + y) & 1) + ((x * y) % 3)) % 2) == 0;
            default:
                return false;
        }
    }

    private static int ComputePenalty(bool[,] modules, int size)
    {
        int penalty = 0;

        for (int y = 0; y < size; y++)
        {
            int runColor = -1;
            int runLength = 0;
            for (int x = 0; x < size; x++)
            {
                int color = modules[y, x] ? 1 : 0;
                if (color == runColor)
                {
                    runLength++;
                }
                else
                {
                    if (runLength >= 5)
                    {
                        penalty += 3 + (runLength - 5);
                    }

                    runColor = color;
                    runLength = 1;
                }
            }

            if (runLength >= 5)
            {
                penalty += 3 + (runLength - 5);
            }
        }

        for (int x = 0; x < size; x++)
        {
            int runColor = -1;
            int runLength = 0;
            for (int y = 0; y < size; y++)
            {
                int color = modules[y, x] ? 1 : 0;
                if (color == runColor)
                {
                    runLength++;
                }
                else
                {
                    if (runLength >= 5)
                    {
                        penalty += 3 + (runLength - 5);
                    }

                    runColor = color;
                    runLength = 1;
                }
            }

            if (runLength >= 5)
            {
                penalty += 3 + (runLength - 5);
            }
        }

        for (int y = 0; y < size - 1; y++)
        {
            for (int x = 0; x < size - 1; x++)
            {
                bool color = modules[y, x];
                if (color == modules[y, x + 1] && color == modules[y + 1, x] && color == modules[y + 1, x + 1])
                {
                    penalty += 3;
                }
            }
        }

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x <= size - 7; x++)
            {
                if (modules[y, x] && !modules[y, x + 1] && modules[y, x + 2] && modules[y, x + 3] && modules[y, x + 4] && !modules[y, x + 5] && modules[y, x + 6])
                {
                    if (x >= 4 && !modules[y, x - 1] && !modules[y, x - 2] && !modules[y, x - 3] && !modules[y, x - 4])
                    {
                        penalty += 40;
                    }

                    if (x + 10 < size && !modules[y, x + 7] && !modules[y, x + 8] && !modules[y, x + 9] && !modules[y, x + 10])
                    {
                        penalty += 40;
                    }
                }
            }
        }

        for (int x = 0; x < size; x++)
        {
            for (int y = 0; y <= size - 7; y++)
            {
                if (modules[y, x] && !modules[y + 1, x] && modules[y + 2, x] && modules[y + 3, x] && modules[y + 4, x] && !modules[y + 5, x] && modules[y + 6, x])
                {
                    if (y >= 4 && !modules[y - 1, x] && !modules[y - 2, x] && !modules[y - 3, x] && !modules[y - 4, x])
                    {
                        penalty += 40;
                    }

                    if (y + 10 < size && !modules[y + 7, x] && !modules[y + 8, x] && !modules[y + 9, x] && !modules[y + 10, x])
                    {
                        penalty += 40;
                    }
                }
            }
        }

        int dark = 0;
        int total = size * size;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                if (modules[y, x])
                {
                    dark++;
                }
            }
        }

        int deviation = Math.Abs(dark * 100 - total * 50);
        penalty += (deviation / (total * 5)) * 10;
        return penalty;
    }

    private static void SetFunction(bool[,] modules, bool[,] isFunction, int x, int y, bool dark)
    {
        modules[y, x] = dark;
        isFunction[y, x] = true;
    }

    private static string RenderSvg(bool[,] modules, int version, int width, int margin)
    {
        int size = 17 + 4 * version;
        int view = size + margin * 2;
        StringBuilder svg = new StringBuilder();
        svg.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"").Append(width).Append("\" height=\"").Append(width).Append("\" viewBox=\"0 0 ").Append(view).Append(" ").Append(view).Append("\" shape-rendering=\"crispEdges\">");
        svg.Append("<path fill=\"#ffffff\" d=\"M0 0h").Append(view).Append("v").Append(view).Append("H0z\"/>");
        svg.Append("<path stroke=\"#000000\" d=\"");

        for (int y = 0; y < size; y++)
        {
            int x = 0;
            bool firstRun = true;
            int previousEnd = 0;
            while (x < size)
            {
                while (x < size && !modules[y, x])
                {
                    x++;
                }

                if (x >= size)
                {
                    break;
                }

                int start = x;
                while (x < size && modules[y, x])
                {
                    x++;
                }

                int length = x - start;
                if (firstRun)
                {
                    svg.Append("M").Append(start + margin).Append(" ").Append(y + margin).Append(".5h").Append(length);
                    firstRun = false;
                }
                else
                {
                    svg.Append("m").Append(start - previousEnd).Append(" 0h").Append(length);
                }

                previousEnd = x;
            }
        }

        svg.Append("\"/></svg>");
        return svg.ToString();
    }
}
'@

if (-not ([System.Management.Automation.PSTypeName]"RosterithmQrCode").Type) {
    Add-Type -TypeDefinition $qrCodeSource -Language CSharp
}

$html = [System.IO.File]::ReadAllText($pagePath, $utf8NoBom)
$match = [regex]::Match($html, '/\* COINS:START \*/\s*const COINS = (\[[\s\S]*?\]);\s*/\* COINS:END \*/')
if (-not $match.Success) {
    throw "Could not find the COINS block in docs/donate/index.html."
}

$coins = ConvertFrom-Json -InputObject $match.Groups[1].Value
$coins = @($coins)
if ($coins.Count -eq 0) {
    throw "The COINS block is empty or is not an array."
}

$missingAddresses = @($coins | Where-Object { [string]::IsNullOrEmpty([string]$_.address) -or ([string]$_.address).StartsWith("YOUR_") })
$generated = 0

foreach ($coin in $coins) {
    if ([string]::IsNullOrEmpty([string]$coin.address) -or ([string]$coin.address).StartsWith("YOUR_")) {
        Write-Warning ("Skipping {0}: invalid address." -f $coin.id)
        continue
    }

    if ([string]::IsNullOrEmpty([string]$coin.qr)) {
        Write-Warning ("Skipping {0}: missing QR path." -f $coin.id)
        continue
    }

    $target = Join-Path $docsDir ([string]$coin.qr)
    $targetDir = Split-Path -Parent $target
    if (-not (Test-Path -LiteralPath $targetDir)) {
        New-Item -ItemType Directory -Path $targetDir -Force | Out-Null
    }

    $svg = [RosterithmQrCode]::GenerateSvg([string]$coin.address, 512, 2)
    [System.IO.File]::WriteAllText($target, $svg, $utf8NoBom)
    Write-Host ("QR  {0} -> {1}" -f ([string]$coin.name).PadRight(14), $coin.qr)
    $generated++
}

$docs = [ordered]@{}
$originals = @{}
foreach ($file in @("DONATE.md", "README.md")) {
    $path = Join-Path $root $file
    $text = [System.IO.File]::ReadAllText($path, $utf8NoBom)
    $originals[$file] = $text
    $docs[$file] = $text
}

foreach ($coin in $coins) {
    if ([string]::IsNullOrEmpty([string]$coin.placeholder) -or [string]::IsNullOrEmpty([string]$coin.address) -or ([string]$coin.address).StartsWith("YOUR_")) {
        continue
    }

    foreach ($file in @($docs.Keys)) {
        $docs[$file] = $docs[$file].Replace([string]$coin.placeholder, [string]$coin.address)
    }
}

foreach ($file in @($docs.Keys)) {
    if ($docs[$file] -ne $originals[$file]) {
        [System.IO.File]::WriteAllText((Join-Path $root $file), $docs[$file], $utf8NoBom)
    }
}

Write-Host ""
Write-Host ("Generated {0} QR code(s)." -f $generated)
Write-Host ""

foreach ($file in @($docs.Keys)) {
    $left = ([regex]::Matches($docs[$file], "YOUR_[A-Z0-9_]+")).Count
    if ($left -gt 0) {
        Write-Warning ("{0} still has {1} placeholder(s)." -f $file, $left)
    }
}

$missingFromDonate = @()
foreach ($coin in $coins) {
    $address = [string]$coin.address
    if (-not [string]::IsNullOrEmpty($address) -and -not $address.StartsWith("YOUR_") -and -not $docs["DONATE.md"].Contains($address)) {
        $missingFromDonate += $coin
        Write-Host ("DONATE.md is missing the {0} address: {1}" -f $coin.id, $address)
    }
}

if ($missingAddresses.Count -gt 0) {
    Write-Host ("`n{0} address(es) in docs/donate/index.html still start with YOUR_." -f $missingAddresses.Count)
    Write-Host "Fix them in docs/donate/index.html and run .\scripts\generate-donate-qr.ps1 again."
    exit 1
} elseif ($missingFromDonate.Count -gt 0) {
    Write-Host "`nUpdate DONATE.md so every address from docs/donate/index.html is present, then run the script again."
    exit 1
} else {
    Write-Host "`nAll addresses look filled in. Scan a few QR codes with your phone before publishing."
}
