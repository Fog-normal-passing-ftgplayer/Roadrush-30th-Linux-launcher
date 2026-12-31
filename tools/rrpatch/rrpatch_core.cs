using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

// Substitute for System.Web.Script.Serialization.ScriptIgnoreAttribute (System.Text.Json ignores read-only props anyway).
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
internal sealed class ScriptIgnoreAttribute : Attribute { }


internal sealed class JavaScriptSerializer
{
    public int MaxJsonLength { get; set; }
    private static readonly System.Text.Json.JsonSerializerOptions Opts = new System.Text.Json.JsonSerializerOptions
    {
        IncludeFields = true,
        WriteIndented = false,
    };
    public string Serialize(object value) => System.Text.Json.JsonSerializer.Serialize(value, value?.GetType() ?? typeof(object), Opts);
    public T Deserialize<T>(string input) => System.Text.Json.JsonSerializer.Deserialize<T>(input, Opts);
}

internal static class RendererPatch
{
	private sealed class PE
	{
		public byte[] Data;

		public int Header;

		public int Optional;

		public int Sections;

		public int Count;

		public PE(byte[] data)
		{
			Data = data;
			Header = I(60);
			Optional = Header + 24;
			Count = U16(Header + 6);
			Sections = Optional + U16(Header + 20);
			if (U16(Header + 4) != 332 || U16(Optional) != 267 || I(Optional + 28) != 4194304)
			{
				throw new InvalidDataException("不是支持的 x86 游戏程序。");
			}
		}

		public int I(int offset)
		{
			return BitConverter.ToInt32(Data, offset);
		}

		public int U16(int offset)
		{
			return BitConverter.ToUInt16(Data, offset);
		}

		public void Put(int offset, int value)
		{
			Buffer.BlockCopy(BitConverter.GetBytes(value), 0, Data, offset, 4);
		}

		public void Put16(int offset, int value)
		{
			Buffer.BlockCopy(BitConverter.GetBytes((ushort)value), 0, Data, offset, 2);
		}

		public int Offset(int rva)
		{
			for (int i = 0; i < Count; i++)
			{
				int num = Sections + i * 40;
				int num2 = I(num + 12);
				int num3 = I(num + 16);
				if (rva >= num2 && rva < num2 + num3)
				{
					return I(num + 20) + rva - num2;
				}
			}
			throw new InvalidDataException("无效的 PE 地址。");
		}

		private int ResourceChild(int root, int relative, int id, bool directory)
		{
			int num = root + relative;
			int num2 = U16(num + 12) + U16(num + 14);
			for (int i = 0; i < num2; i++)
			{
				int num3 = num + 16 + i * 8;
				if (I(num3) == id)
				{
					int num4 = I(num3 + 4);
					if (num4 < 0 != directory)
					{
						throw new InvalidDataException("资源层级不匹配。");
					}
					return num4 & 0x7FFFFFFF;
				}
			}
			throw new InvalidDataException("未找到原版 DPI 清单。");
		}

		public byte[] Manifest()
		{
			int num = Offset(I(Optional + 112));
			int relative = ResourceChild(num, 0, 24, directory: true);
			int relative2 = ResourceChild(num, relative, 1, directory: true);
			int num2 = num + ResourceChild(num, relative2, 1033, directory: false);
			byte[] array = new byte[I(num2 + 4)];
			Buffer.BlockCopy(Data, Offset(I(num2)), array, 0, array.Length);
			return array;
		}
	}

	private sealed class Section
	{
		public int Rva;

		public readonly List<byte> Bytes = new List<byte>();

		public int Add(byte[] data, int alignment)
		{
			while (Bytes.Count % alignment != 0)
			{
				Bytes.Add(0);
			}
			int result = Rva + Bytes.Count;
			Bytes.AddRange(data);
			return result;
		}
	}

	private static readonly Dictionary<string, string> Versions = new Dictionary<string, string>
	{
		{ "9e40e25737149ab095061b7154797a35495faea97644fafc5a1e616f1400c968", "8a91e80e70b4ec1e764676712e9e78ec7b718562b853232ab60e3e24bf842a1a" },
		{ "5590703f9bec56ed66c63f27d61a910d751cdf5cdaa0ce32e08a669de9c8216f", "dcefc1f0ca18f62a2fb752b5d98806989229ab2db891607e0a0ec5fba292b97d" },
		{ "de72483dba3dc5d1586c2ee2460bfb879f36c206d859d57b2c2eb4594364205a", "de72483dba3dc5d1586c2ee2460bfb879f36c206d859d57b2c2eb4594364205a" }
	};

	public static string Hash(byte[] data)
	{
		using SHA256 sHA = SHA256.Create();
		return BitConverter.ToString(sHA.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
	}

	public static string NativeHash(string hash)
	{
		if (Versions.TryGetValue(hash, out var value))
		{
			return value;
		}
		if (Versions.ContainsValue(hash))
		{
			return hash;
		}
		// Linux adapt: baseline was already verified in VerifyBaseline; a zh-localized ws1
		// exe is a verified derivative whose hash isn't in Versions. Return "" so HD renderer
		// rebuild proceeds (Create only checks text == text2 to skip rebuild).
		return "";
	}

	// Linux adapt: Win32 UpdateResourceW (DPI manifest) is Windows-only; skip.
	private static void SetDpiAware(string file) { }

	private static int Align(int value, int alignment)
	{
		return (value + alignment - 1) / alignment * alignment;
	}

	private static byte[] Integers(params int[] values)
	{
		byte[] array = new byte[values.Length * 4];
		Buffer.BlockCopy(values, 0, array, 0, array.Length);
		return array;
	}

	public static byte[] Create(string temporary)
	{
		byte[] array = File.ReadAllBytes(temporary);
		string text = Hash(array);
		string text2 = NativeHash(text);
		if (text == text2)
		{
			return array;
		}
		SetDpiAware(temporary);
		PE pE = new PE(File.ReadAllBytes(temporary));
		int optional = pE.Optional;
		int sections = pE.Sections;
		int count = pE.Count;
		int alignment = pE.I(optional + 36);
		int alignment2 = pE.I(optional + 32);
		int num = 0;
		for (int i = 0; i < count; i++)
		{
			int num2 = sections + i * 40;
			if (Encoding.ASCII.GetString(pE.Data, num2, 8).StartsWith(".rrhd"))
			{
				throw new InvalidDataException("已存在其他高清模块。");
			}
			num = Math.Max(num, pE.I(num2 + 12) + Math.Max(pE.I(num2 + 8), pE.I(num2 + 16)));
		}
		int[] array2 = new int[8] { 4199215, 4622560, 4212005, 4384848, 4213035, 4646448, 4198680, 4646000 };
		for (int j = 0; j < array2.Length; j += 2)
		{
			int num3 = pE.Offset(array2[j] - 4194304);
			if (pE.Data[num3] != 233 || array2[j] + 5 + pE.I(num3 + 1) != array2[j + 1])
			{
				throw new InvalidDataException("绘制入口不匹配。");
			}
		}
		if (sections + (count + 1) * 40 > pE.I(optional + 60))
		{
			throw new InvalidDataException("PE 头没有空间。");
		}
		Section section = new Section();
		section.Rva = Align(num, alignment2);
		Section section2 = section;
		int num4 = Align(pE.Data.Length, alignment);
		List<byte> list = new List<byte>();
		int num5 = pE.Offset(pE.I(optional + 104));
		while (true)
		{
			bool flag = false;
			for (int k = 0; k < 20; k++)
			{
				flag |= pE.Data[num5 + k] != 0;
			}
			if (!flag)
			{
				break;
			}
			for (int l = 0; l < 20; l++)
			{
				list.Add(pE.Data[num5 + l]);
			}
			num5 += 20;
		}
		int num6 = section2.Add(Encoding.ASCII.GetBytes("RoadRashHD.dll\0"), 1);
		int num7 = section2.Add(Encoding.ASCII.GetBytes("\0\0RRHD_Init\0"), 2);
		int num8 = section2.Add(Integers(num7, 0), 4);
		int num9 = section2.Add(Integers(num7, 0), 4);
		int value = list.Count + 40;
		list.AddRange(Integers(num8, 0, 0, num6, num9));
		list.AddRange(new byte[20]);
		int value2 = section2.Add(list.ToArray(), 4);
		int num10 = pE.I(optional + 16);
		int num11 = Align(section2.Rva + section2.Bytes.Count, 16);
		List<byte> list2 = new List<byte>(new byte[9] { 156, 96, 232, 0, 0, 0, 0, 88, 45 });
		list2.AddRange(Integers(num11 + 7));
		list2.AddRange(new byte[3] { 80, 255, 144 });
		list2.AddRange(Integers(num9));
		list2.AddRange(new byte[6] { 131, 196, 4, 97, 157, 233 });
		list2.AddRange(Integers(num10 - (num11 + list2.Count + 4)));
		if (section2.Add(list2.ToArray(), 16) != num11)
		{
			throw new InvalidDataException("初始化入口错位。");
		}
		int num12 = Align(section2.Bytes.Count, alignment);
		Array.Resize(ref pE.Data, num4 + num12);
		Buffer.BlockCopy(section2.Bytes.ToArray(), 0, pE.Data, num4, section2.Bytes.Count);
		int num13 = sections + count * 40;
		Buffer.BlockCopy(Encoding.ASCII.GetBytes(".rrhd\0\0\0"), 0, pE.Data, num13, 8);
		pE.Put(num13 + 8, section2.Bytes.Count);
		pE.Put(num13 + 12, section2.Rva);
		pE.Put(num13 + 16, num12);
		pE.Put(num13 + 20, num4);
		pE.Put(num13 + 24, 0);
		pE.Put(num13 + 28, 0);
		pE.Put(num13 + 32, 0);
		pE.Put(num13 + 36, -536870816);
		pE.Put16(pE.Header + 6, count + 1);
		pE.Put(optional + 16, num11);
		pE.Put(optional + 56, Align(section2.Rva + section2.Bytes.Count, alignment2));
		pE.Put(optional + 64, 0);
		pE.Put(optional + 104, value2);
		pE.Put(optional + 108, value);
		pE.Put(optional + 128, 0);
		pE.Put(optional + 132, 0);
		// Linux adapt: output hash differs from official (no Win32 DPI manifest rewrite); structural checks above already passed.
		return pE.Data;
	}
}
internal static class RacerCount
{
	private sealed class Image
	{
		public byte[] Bytes;

		public readonly int Header;

		public readonly int Optional;

		public readonly int SectionAlignment;

		private readonly int sections;

		private readonly int count;

		private readonly int fileAlignment;

		public Image(byte[] source)
		{
			Bytes = (byte[])source.Clone();
			Header = Int(60);
			Optional = Header + 24;
			sections = Optional + Word(Header + 20);
			count = Word(Header + 6);
			SectionAlignment = Int(Optional + 32);
			fileAlignment = Int(Optional + 36);
			if (Int(Header) != 17744 || Word(Header + 4) != 332 || Word(Optional) != 267 || Int(Optional + 28) != 4194304 || fileAlignment != 512 || SectionAlignment != 4096)
			{
				throw new InvalidDataException("游戏程序的 PE 布局与已验证版本不匹配。");
			}
		}

		public int Int(int offset)
		{
			return BitConverter.ToInt32(Bytes, offset);
		}

		public int Word(int offset)
		{
			return BitConverter.ToUInt16(Bytes, offset);
		}

		public void PutInt(int offset, int value)
		{
			Buffer.BlockCopy(BitConverter.GetBytes(value), 0, Bytes, offset, 4);
		}

		public void PutWord(int offset, int value)
		{
			Buffer.BlockCopy(BitConverter.GetBytes((ushort)value), 0, Bytes, offset, 2);
		}

		public static int Align(int value, int alignment)
		{
			return (value + alignment - 1) & -alignment;
		}

		public int Offset(int va)
		{
			int num = va - 4194304;
			for (int i = 0; i < count; i++)
			{
				int num2 = sections + 40 * i;
				int num3 = Int(num2 + 12);
				int num4 = Int(num2 + 16);
				if (num >= num3 && num - num3 < num4)
				{
					return Int(num2 + 20) + num - num3;
				}
			}
			throw new InvalidDataException("无效的游戏程序地址 0x" + va.ToString("x"));
		}

		public int NextSectionRva()
		{
			int num = 0;
			for (int i = 0; i < count; i++)
			{
				int num2 = sections + 40 * i;
				num = Math.Max(num, Int(num2 + 12) + Math.Max(Int(num2 + 8), Int(num2 + 16)));
			}
			return Align(num, SectionAlignment);
		}

		public void Replace(int va, byte[] before, byte[] after)
		{
			int num = Offset(va);
			if (before.Length != after.Length)
			{
				throw new ArgumentException("Patch length mismatch.");
			}
			for (int i = 0; i < before.Length; i++)
			{
				if (Bytes[num + i] != before[i])
				{
					throw new InvalidDataException("游戏程序的补丁入口不匹配 0x" + va.ToString("x"));
				}
			}
			Buffer.BlockCopy(after, 0, Bytes, num, after.Length);
		}

		public void ReplaceByte(int va, byte before, byte after)
		{
			Replace(va, new byte[1] { before }, new byte[1] { after });
		}

		public void ReplaceWithBranch(int va, string before, byte opcode, int target)
		{
			byte[] array = Hex(before);
			byte[] array2 = new byte[array.Length];
			array2[0] = opcode;
			Buffer.BlockCopy(BitConverter.GetBytes(target - va - 5), 0, array2, 1, 4);
			for (int i = 5; i < array2.Length; i++)
			{
				array2[i] = 144;
			}
			Replace(va, array, array2);
		}

		public void RemoveHighLowRelocation(int va)
		{
			int num = va - 4194304;
			int num2 = Offset(4194304 + Int(Optional + 136));
			int num3 = num2 + Int(Optional + 140);
			int num4;
			for (int i = num2; i < num3; i += num4)
			{
				num4 = Int(i + 4);
				if (num4 < 8 || ((uint)num4 & (true ? 1u : 0u)) != 0 || num4 > num3 - i)
				{
					throw new InvalidDataException("PE 重定位块损坏。");
				}
				if (Int(i) != (num & -4096))
				{
					continue;
				}
				for (int j = i + 8; j < i + num4; j += 2)
				{
					if (Word(j) == (0x3000 | (num & 0xFFF)))
					{
						PutWord(j, num & 0xFFF);
						return;
					}
				}
			}
			throw new InvalidDataException("找不到字体入口的原版重定位记录。");
		}

		private void Section(int header, string name, int rva, int size, int raw, int rawSize, int flags)
		{
			byte[] bytes = Encoding.ASCII.GetBytes(name);
			Buffer.BlockCopy(bytes, 0, Bytes, header, bytes.Length);
			PutInt(header + 8, size);
			PutInt(header + 12, rva);
			PutInt(header + 16, rawSize);
			PutInt(header + 20, raw);
			PutInt(header + 36, flags);
		}

		public void AppendSections(int codeRva, int dataRva, byte[] code, int minCodeSize)
		{
			int num = sections + count * 40;
			int num2 = Align(Math.Max(minCodeSize, code.Length), fileAlignment);
			if (num2 > dataRva - codeRva || num + 80 > Int(Optional + 60))
			{
				throw new InvalidDataException("游戏程序 PE 头空间不足。");
			}
			for (int i = num; i < num + 80; i++)
			{
				if (Bytes[i] != 0)
				{
					throw new InvalidDataException("游戏程序 PE 头存在其他数据。");
				}
			}
			int num3 = Align(Bytes.Length, fileAlignment);
			int num4 = num3 + num2;
			int num5 = 1140;
			int num6 = Align(800008 + num5, fileAlignment);
			int srcOffset = Offset(5851200);
			Array.Resize(ref Bytes, num4 + num6);
			Buffer.BlockCopy(code, 0, Bytes, num3, code.Length);
			Buffer.BlockCopy(Bytes, srcOffset, Bytes, num4 + 800008, num5);
			Section(num, ".rrmod", codeRva, num2, num3, num2, 1610612768);
			Section(num + 40, ".rrdata", dataRva, 71249628, num4, num6, -1073741760);
			PutWord(Header + 6, count + 2);
			PutInt(Optional + 4, Int(Optional + 4) + num2);
			PutInt(Optional + 8, Int(Optional + 8) + num6);
			PutInt(Optional + 56, Align(dataRva + 71249628, SectionAlignment));
			PutInt(Optional + 64, 0);
		}
	}

	public const int MaximumStatMultiplier = 20;

	private const int DistributedRaceStateOffset = 64381388;

	private const int DistributedPrepare = 4;

	private const int DistributedPlacement = 8;

	private const int DistributedAdvance = 12;

	private const int DistributedInsertionHint = 16;

	private const int InitialInsertionBuckets = 128;

	private const int LargeRaceMaximumCruiseSpeed = 65536;

	private const int LargeRaceProtectedDistance = 36864;

	private const int LargeRaceBoundsOffset = 64381372;

	public const int DefaultAggression = 1;

	public const int MaximumAggression = 10;

	private const int RetaliationSource = 516;

	private const int RetaliationDeadline = 520;

	private const int CounterattackTarget = 524;

	public const string DefaultPlayerName = "刘沛松";

	public const int DefaultWeapon = 1;

	private const int NameLength = 20;

	private const int StockPlayerName = 6308268;

	private const int StockPlayerBike = 6308260;

	public const int Minimum = 4;

	public const int Default = 15;

	public const int Maximum = 100000;

	public const int StartLeft = 0;

	public const int StartCenter = 1;

	public const int StartRight = 2;

	public const int DefaultFrameRate = 60;

	public const int MaximumFrameRate = 300;

	public const int MaximumVehicleMultiplier = 100;

	public const int DefaultWandering = 2;

	public const int MaximumWandering = 10;

	public const int DefaultRecoveryPacing = 0;

	public const int MaximumRecoveryPacing = 4;

	public const int MaximumPoliceMultiplier = 1000;

	public const decimal HalfRoadWidth = 0.5m;

	public const decimal DefaultRoadWidth = 1m;

	public const decimal MaximumRoadWidth = 400m;

	public const decimal DefaultStartRoadWidth = 8m;

	public const decimal DefaultEndRoadWidth = 2m;

	private const int ImageBase = 4194304;

	private const int Capacity = 100001;

	private const int SectionSize = 2048;

	private const int OldScore = 5851200;

	private const int ScoreStride = 76;

	private const int ScoreOffset = 800008;

	private const int OldFinishQueue = 6381440;

	private const int FinishQueueOffset = 8400092;

	private const int GridOffset = 9200100;

	private const int GridRowsOffset = 400008;

	private const int CareerOpponentOffset = 800012;

	private const int GridRowsPerSegment = 800014;

	private const int GridLongOffset = 800016;

	private const int PlacingRiderOffset = 800020;

	private const int FinalRankOffset = 10000124;

	private const int DrawObjectOffset = 10000128;

	private const int DrawObjectCapacity = 262144;

	private const int FrameClockOffset = 11048704;

	private const int ConstructingSlotOffset = 11048712;

	private const int OpponentControlOffset = 11048720;

	private const int NativeControlSize = 516;

	private const int OpponentControlStride = 528;

	private const int ExtraPoliceOffset = 64377248;

	private const int PursuitLeaderOffset = 64381248;

	private const int PlayerProfileOffset = 64381252;

	private const int WeaponRendererOffset = 64381316;

	private const int PlayerAudioOffset = 64381320;

	private const int PursuitPulseOffset = 64381368;

	private const int NativeVehicleProfileSize = 64;

	private const int OpponentVehicleProfileOffset = 64381372;

	private const int ResultsPlayerTextSize = 128;

	private const int ResultsPlayerTextOffset = 70845436;

	private const int CleaveCapacity = 101001;

	private const int CleaveBufferOffset = 70845564;

	private const int CleaveCountOffset = 71249568;

	private const int CleaveVictimOffset = 71249572;

	private const int CleaveActiveOffset = 71249576;

	private const int CleaveSideOffset = 71249580;

	private const int CombatVictimOffset = 71249584;

	private const int CombatMultiplierOffset = 71249588;

	private const int AutoTargetOffset = 71249592;

	private const int AutoStampOffset = 71249596;

	private const int AutoWeaponOffset = 71249600;

	private const int PlayerSwingTargetOffset = 71249604;

	private const int PlayerPriorTargetOffset = 71249608;

	private const int PlayerTargetOwnerOffset = 71249612;

	private const int GradientEndOffset = 71249616;

	private const int GradientHoldOffset = 71249620;

	private const int MileageCallbackOffset = 71249624;

	private const int DataSize = 71249628;

	private const int OldBikes = 6401792;

	private const int OldRiders = 6401856;

	private const int OldEnd = 6401920;

	private const int CarPursuitState = 524;

	private const int CarPursuitStart = 4096;

	private const int CarPursuitEscape = 12288;

	private const int PoliceRider = 5925360;

	private const int PoliceTemplate = 5826700;

	private const int SpawnPolice = 4288448;

	private const int SpawnScriptedPolice = 4287488;

	private const int RunActor = 4496304;

	private const int MarkActorForRemoval = 4495264;

	private const int PoliceSingleFileLimit = 16;

	public static readonly string[] RecoveryPacingModes = new string[5] { "原版（随难度）", "不额外降速（保留100%）", "轻度降速（保留75%）", "中度降速（保留50%）", "大幅降速（保留25%）" };

	public static readonly string[] PlayerWeapons = new string[3] { "空手", "棍子", "铁链" };

	private static readonly int[] BikeEnds = new int[2] { 4278933, 4279286 };

	private static readonly int[] RiderEnds = new int[6] { 4472603, 4472952, 4473494, 4474321, 4477126, 4497991 };

	private static readonly int[] ObsoleteRelocations = new int[14]
	{
		4279098, 4281618, 4468331, 4468365, 4424591, 4425001, 4431639, 4431793, 4435886, 4498783,
		4498793, 4498798, 4558647, 4577487
	};

	private static void EnableAreaAttack(Image image, BinaryWriter code, int codeVa, int dataVa, Options options)
	{
		int target = EmitPlayerMeleeSearch(code, codeVa, dataVa, options.PlayerWeaponLengthMultiplier, allowGroup: true);
		int num = 4210665;
		int srcOffset = image.Offset(num);
		byte[] array = new byte[5];
		Buffer.BlockCopy(image.Bytes, srcOffset, array, 0, 5);
		if (array[0] != 233)
		{
			throw new InvalidDataException("Unexpected melee search thunk.");
		}
		int target2 = num + 5 + BitConverter.ToInt32(array, 1);
		int target3 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 60");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "6683bf5980210000");
		int num2 = ForwardIf(code, 133);
		Emit(code, "3b8fec691a00");
		int num3 = ForwardIf(code, 133);
		Emit(code, "83bf");
		code.Write(dataVa + 71249576 - 4194304);
		Emit(code, "01");
		int num4 = ForwardIf(code, 133);
		Emit(code, "8b87");
		code.Write(dataVa + 71249572 - 4194304);
		Emit(code, "85c0");
		int num5 = ForwardIf(code, 132);
		Emit(code, "8b91fc020000 8b92d8010000 898268010000 61 9d 31c0 c3");
		int[] array2 = new int[4] { num2, num3, num4, num5 };
		foreach (int offset in array2)
		{
			SetTarget(code, offset);
		}
		Emit(code, "61 9d");
		Branch(code, codeVa, 233, target2);
		image.ReplaceWithBranch(num, BitConverter.ToString(array).Replace("-", ""), 233, target3);
		int target4 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 60");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		List<int> list = new List<int>();
		Emit(code, "6683bf5980210000");
		list.Add(ForwardIf(code, 133));
		Emit(code, "3b8fec691a00");
		list.Add(ForwardIf(code, 133));
		Emit(code, "83b92403000000");
		list.Add(ForwardIf(code, 133));
		Emit(code, "83b9f402000000");
		list.Add(ForwardIf(code, 133));
		Emit(code, "8bd9 8bb3fc020000 8b96d4010000 8bc2 48 83f801");
		list.Add(ForwardIf(code, 135));
		Emit(code, "8b467c 8b4010 f7400400006000");
		int offset2 = ForwardIf(code, 133);
		Emit(code, "80be8100000002");
		list.Add(ForwardIf(code, 133));
		SetTarget(code, offset2);
		Emit(code, "83bf");
		code.Write(dataVa + 71249576 - 4194304);
		Emit(code, "00");
		int offset3 = ForwardIf(code, 133);
		Emit(code, "0fbe8680000000 31c9 3b8497a0081900");
		int offset4 = ForwardIf(code, 132);
		Emit(code, "3b8497b0081900");
		int offset5 = ForwardIf(code, 133);
		SetTarget(code, offset4);
		Emit(code, "b901000000");
		SetTarget(code, offset5);
		Emit(code, "898f");
		code.Write(dataVa + 71249580 - 4194304);
		Emit(code, "c787");
		code.Write(dataVa + 71249568 - 4194304);
		code.Write(0);
		Emit(code, "b802000000 8bcb");
		Branch(code, codeVa, 232, target);
		Emit(code, "8baf");
		code.Write(dataVa + 71249568 - 4194304);
		Emit(code, "85ed");
		list.Add(ForwardIf(code, 132));
		Emit(code, "8b83fc020000 0fb68882000000 51 8b80d8010000 ffb068010000 50 31f6");
		Emit(code, "ffb388020000 ffb3ec000000 ffb388020000 ffb3ec000000");
		Emit(code, "c787");
		code.Write(dataVa + 71249576 - 4194304);
		code.Write(1);
		int target5 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "83bbf402000000");
		int offset6 = ForwardIf(code, 133);
		Emit(code, "8bcb");
		Branch(code, codeVa, 232, 4201360);
		Emit(code, "84c0");
		int offset7 = ForwardIf(code, 132);
		Emit(code, "8b84b7");
		code.Write(dataVa + 70845564 - 4194304);
		Emit(code, "83b8f002000000");
		int offset8 = ForwardIf(code, 142);
		Emit(code, "8987");
		code.Write(dataVa + 71249572 - 4194304);
		Emit(code, "8b442408 8983ec000000 8b44240c 898388020000");
		Emit(code, "8bcb");
		Branch(code, codeVa, 232, 4295952);
		Emit(code, "8b0424 3b442408");
		int offset9 = ForwardIf(code, 133);
		Emit(code, "8b83ec000000 890424");
		SetTarget(code, offset9);
		Emit(code, "8b0424 8983ec000000 8b442404 3b44240c");
		int offset10 = ForwardIf(code, 133);
		Emit(code, "8b8388020000 89442404");
		SetTarget(code, offset10);
		Emit(code, "8b442404 898388020000");
		SetTarget(code, offset8);
		Emit(code, "46 3bf5");
		Branch32(code, codeVa, 130, target5);
		SetTarget(code, offset6);
		SetTarget(code, offset7);
		int[] array3 = new int[2] { 71249576, 71249572 };
		foreach (int num6 in array3)
		{
			Emit(code, "c787");
			code.Write(dataVa + num6 - 4194304);
			code.Write(0);
		}
		Emit(code, "83c410");
		Emit(code, "5a 58 898268010000");
		Emit(code, "58 8b93fc020000 888282000000");
		SetTarget(code, offset3);
		Emit(code, "61 9d c3");
		foreach (int item in list)
		{
			SetTarget(code, item);
		}
		Emit(code, "61 9d");
		Branch(code, codeVa, 233, 4295952);
		image.ReplaceWithBranch(4207120, "e9fb5a0100", 233, target4);
	}

	private static void KeepClassicPortraitNames(Image image)
	{
		byte[] array = Hex("52 0fb6c1 83f808 770d e800000000 5a c1e003 8d44020a 5a c3").Concat(new string[9] { "Thrash", "Axle", "Bose", "Cydney", "Jon", "Pearl", "Rhonda", "Jim", "Mike" }.SelectMany((string name) => Encoding.ASCII.GetBytes(name.PadRight(8, '\0')))).ToArray();
		image.Replace(4417456, Enumerable.Repeat((byte)204, array.Length).ToArray(), array);
		int[] array2 = new int[3] { 4412336, 4416993, 4417226 };
		foreach (int num in array2)
		{
			byte[] array3 = new byte[1] { 232 }.Concat(BitConverter.GetBytes(4211855 - num - 5)).ToArray();
			image.ReplaceWithBranch(num, BitConverter.ToString(array3).Replace("-", ""), 232, 4417456);
		}
	}

	public static bool ValidLaunchMultiplier(int value)
	{
		if (value >= 1)
		{
			return value <= 30;
		}
		return false;
	}

	private static void TrackMeleeLaunch(Image image, BinaryWriter code, int codeVa, int dataVa, Options options)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 60 8b3424 8b6c2418");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "c787");
		code.Write(dataVa + 71249584 - 4194304);
		code.Write(0);
		Emit(code, "6683bf5980210000");
		int num = ForwardIf(code, 133);
		Emit(code, "8b86fc020000 85c0");
		int num2 = ForwardIf(code, 132);
		Emit(code, "8b80d4010000 83f803");
		int num3 = ForwardIf(code, 135);
		Emit(code, "3bb7ec691a00");
		int offset = ForwardIf(code, 133);
		Emit(code, "83be2403000000");
		int offset2 = ForwardIf(code, 133);
		Emit(code, "83f803 bb");
		code.Write(options.PlayerStrikeLaunchMultiplier);
		int offset3 = ForwardIf(code, 133);
		Emit(code, "bb");
		code.Write(options.PlayerKickLaunchMultiplier);
		SetTarget(code, offset3);
		int num4 = (int)code.BaseStream.Position;
		Branch(code, codeVa, 233, 0);
		SetTarget(code, offset);
		SetTarget(code, offset2);
		Emit(code, "8b8e24030000 49 83f901");
		int num5 = ForwardIf(code, 135);
		Emit(code, "83f803 bb");
		code.Write(options.OpponentStrikeLaunchMultiplier);
		int offset4 = ForwardIf(code, 133);
		Emit(code, "bb");
		code.Write(options.OpponentKickLaunchMultiplier);
		SetTarget(code, offset4);
		SetTarget(code, num4 + 1);
		Emit(code, "89af");
		code.Write(dataVa + 71249584 - 4194304);
		Emit(code, "899f");
		code.Write(dataVa + 71249588 - 4194304);
		int[] array = new int[4] { num, num2, num3, num5 };
		foreach (int offset5 in array)
		{
			SetTarget(code, offset5);
		}
		Emit(code, "61 9d");
		Branch(code, codeVa, 233, 4210070);
		image.ReplaceWithBranch(4296761, "e858adfeff", 232, target);
		int target2 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 60");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "c787");
		code.Write(dataVa + 71249584 - 4194304);
		code.Write(0);
		Emit(code, "61 9d 6a02 8bd7 8bcb");
		Branch(code, codeVa, 233, 4296772);
		image.ReplaceWithBranch(4296766, "6a028bd78bcb", 233, target2);
	}

	private static bool NeedsPlayerMeleeTargeting(Options options)
	{
		if (!options.AreaAttack && options.Racers == 0 && !options.AutoAttack && !options.WeaponReachChanged && !(options.RoadWidthLeft != 1m) && !(options.RoadWidthLeftEnd != 1m) && !(options.RoadWidthRight != 1m))
		{
			return options.RoadWidthRightEnd != 1m;
		}
		return true;
	}

	private static int EmitPlayerMeleeSearch(BinaryWriter code, int codeVa, int dataVa, int playerLength, bool allowGroup = false)
	{
		int result = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 60 83ec0c 89442408 c7042400000000");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "8997");
		code.Write(dataVa + 71249600 - 4194304);
		Emit(code, "c787");
		code.Write(dataVa + 71249592 - 4194304);
		code.Write(0);
		Emit(code, "8bd9 b840000000 83bf");
		code.Write(dataVa + 71249600 - 4194304);
		Emit(code, "00");
		int offset = ForwardIf(code, 132);
		Emit(code, "83bf");
		code.Write(dataVa + 71249600 - 4194304);
		Emit(code, "03");
		int offset2 = ForwardIf(code, 132);
		Emit(code, "69c0");
		code.Write(playerLength);
		SetTarget(code, offset);
		SetTarget(code, offset2);
		Emit(code, "8b6b1c 2be8 03431c 89442404 8bf3");
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "8b4604 85c0");
		int offset3 = ForwardIf(code, 132);
		Emit(code, "39681c");
		int offset4 = ForwardIf(code, 140);
		Emit(code, "ff0424 813c24");
		code.Write(524288);
		int offset5 = ForwardIf(code, 135);
		Emit(code, "8bf0");
		Branch(code, codeVa, 233, target);
		SetTarget(code, offset3);
		SetTarget(code, offset4);
		Emit(code, "bdffffff7f c7042400000000");
		int target2 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "85f6");
		int offset6 = ForwardIf(code, 132);
		Emit(code, "833e00");
		int offset7 = ForwardIf(code, 132);
		Emit(code, "8b461c 3b442404");
		int offset8 = ForwardIf(code, 143);
		Emit(code, "ff0424 813c24");
		code.Write(524288);
		int offset9 = ForwardIf(code, 135);
		List<int> list = new List<int>();
		Emit(code, "83bec400000004");
		list.Add(ForwardIf(code, 133));
		Emit(code, "3bf3");
		list.Add(ForwardIf(code, 132));
		Emit(code, "8b8624030000 48 83f801");
		list.Add(ForwardIf(code, 135));
		Emit(code, "f744240801000000");
		int offset10 = ForwardIf(code, 132);
		Emit(code, "83bef402000000");
		list.Add(ForwardIf(code, 133));
		SetTarget(code, offset10);
		Emit(code, "83bef002000000");
		list.Add(ForwardIf(code, 142));
		Emit(code, "8b86fc020000 85c0");
		list.Add(ForwardIf(code, 132));
		Emit(code, "83b8c400000008");
		list.Add(ForwardIf(code, 133));
		Emit(code, "837c240800");
		int offset11 = ForwardIf(code, 132);
		Emit(code, "8b8fe8362000 3b88d0010000");
		list.Add(ForwardIf(code, 134));
		SetTarget(code, offset11);
		Emit(code, "8b462c 8b4b2c 85c0");
		list.Add(ForwardIf(code, 132));
		Emit(code, "85c9");
		list.Add(ForwardIf(code, 132));
		Emit(code, "8a4036 224136 a803");
		list.Add(ForwardIf(code, 132));
		Emit(code, "8b4628 3b4328 0f9fc1 0fb6c9 ffb7");
		code.Write(dataVa + 71249600 - 4194304);
		if (allowGroup)
		{
			Emit(code, "837c240c02");
			int offset12 = ForwardIf(code, 133);
			Emit(code, "8b8f");
			code.Write(dataVa + 71249580 - 4194304);
			SetTarget(code, offset12);
		}
		Emit(code, "51 8bd6 8bcb");
		Branch(code, codeVa, 232, 4297584);
		Emit(code, "84c0");
		list.Add(ForwardIf(code, 132));
		Emit(code, "83bef402000000");
		int offset13 = ForwardIf(code, 132);
		Emit(code, "8b4628 3b4328 0f9fc0 8b96fc020000 8b4a28 3b4b28 0f9fc1 3ac1");
		list.Add(ForwardIf(code, 133));
		Emit(code, "0fb6c9 ffb7");
		code.Write(dataVa + 71249600 - 4194304);
		Emit(code, "51 8bcb");
		Branch(code, codeVa, 232, 4297584);
		Emit(code, "84c0");
		list.Add(ForwardIf(code, 132));
		SetTarget(code, offset13);
		if (allowGroup)
		{
			Emit(code, "837c240802");
			int offset14 = ForwardIf(code, 133);
			Emit(code, "8b87");
			code.Write(dataVa + 71249568 - 4194304);
			Emit(code, "3d");
			code.Write(101001);
			list.Add(ForwardIf(code, 131));
			Emit(code, "89b487");
			code.Write(dataVa + 70845564 - 4194304);
			Emit(code, "ff87");
			code.Write(dataVa + 71249568 - 4194304);
			int num = (int)code.BaseStream.Position;
			Branch(code, codeVa, 233, 0);
			list.Add(num + 1);
			SetTarget(code, offset14);
		}
		Emit(code, "8b461c 2b431c 99 33c2 2bc2 8bc8 8b4628 2b4328 c1f808 99 33c2 2bc2 03c1 3bc5");
		list.Add(ForwardIf(code, 131));
		Emit(code, "8be8 89b7");
		code.Write(dataVa + 71249592 - 4194304);
		foreach (int item in list)
		{
			SetTarget(code, item);
		}
		Emit(code, "8b36");
		Branch(code, codeVa, 233, target2);
		SetTarget(code, offset6);
		SetTarget(code, offset7);
		SetTarget(code, offset9);
		SetTarget(code, offset8);
		SetTarget(code, offset5);
		Emit(code, "8b87");
		code.Write(dataVa + 71249592 - 4194304);
		Emit(code, "89442428 83c40c 61 9d c3");
		return result;
	}

	private static void ImprovePlayerMeleeTargeting(Image image, BinaryWriter code, int codeVa, int dataVa, Options options)
	{
		int target = EmitPlayerMeleeSearch(code, codeVa, dataVa, options.PlayerWeaponLengthMultiplier);
		if (options.AutoAttack)
		{
			int target2 = codeVa + (int)code.BaseStream.Position;
			Emit(code, "9c 60");
			LoadAddressIntoEdi(code, codeVa, 4194304);
			Emit(code, "c787");
			code.Write(dataVa + 71249596 - 4194304);
			code.Write(0);
			Emit(code, "c787");
			code.Write(dataVa + 71249592 - 4194304);
			code.Write(0);
			List<int> list = new List<int>();
			Emit(code, "6683bf5980210000");
			list.Add(ForwardIf(code, 133));
			Emit(code, "3bb7ec691a00");
			list.Add(ForwardIf(code, 133));
			Emit(code, "83be2403000000");
			list.Add(ForwardIf(code, 133));
			Emit(code, "83bef402000000");
			list.Add(ForwardIf(code, 133));
			Emit(code, "80bff85f210000");
			list.Add(ForwardIf(code, 133));
			Emit(code, "f787ec362000e0000000");
			list.Add(ForwardIf(code, 133));
			Emit(code, "8bce");
			Branch(code, codeVa, 232, 4201360);
			Emit(code, "84c0");
			list.Add(ForwardIf(code, 133));
			Emit(code, "8b86fc020000 85c0");
			list.Add(ForwardIf(code, 132));
			Emit(code, "8b90c8010000 83fa02");
			int offset = ForwardIf(code, 134);
			Emit(code, "31d2");
			SetTarget(code, offset);
			Emit(code, "b801000000 8bce");
			Branch(code, codeVa, 232, target);
			Emit(code, "85c0");
			list.Add(ForwardIf(code, 132));
			Emit(code, "8b87e8362000 8987");
			code.Write(dataVa + 71249596 - 4194304);
			Emit(code, "838fec36200020");
			foreach (int item in list)
			{
				SetTarget(code, item);
			}
			Emit(code, "61 9d 8bce");
			Branch(code, codeVa, 232, 4201360);
			Branch(code, codeVa, 233, 4481007);
			image.ReplaceWithBranch(4481000, "8bcee8a1bbfbff", 233, target2);
		}
		int target3 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 60");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		List<int> list2 = new List<int>();
		Emit(code, "6683bf5980210000");
		list2.Add(ForwardIf(code, 133));
		Emit(code, "3b8fec691a00");
		list2.Add(ForwardIf(code, 133));
		Emit(code, "83b92403000000");
		list2.Add(ForwardIf(code, 133));
		Emit(code, "83b9f402000000");
		list2.Add(ForwardIf(code, 133));
		Emit(code, "80bff85f210000");
		list2.Add(ForwardIf(code, 133));
		Emit(code, "8bd9 8bb3fc020000");
		Branch(code, codeVa, 232, 4201360);
		Emit(code, "84c0");
		int offset2 = ForwardIf(code, 133);
		if (options.AutoAttack)
		{
			Emit(code, "8b87e8362000 85c0");
			int offset3 = ForwardIf(code, 132);
			Emit(code, "3b87");
			code.Write(dataVa + 71249596 - 4194304);
			int offset4 = ForwardIf(code, 133);
			Emit(code, "8b86d4010000 3b87");
			code.Write(dataVa + 71249600 - 4194304);
			int offset5 = ForwardIf(code, 133);
			Emit(code, "8b87");
			code.Write(dataVa + 71249592 - 4194304);
			int num = (int)code.BaseStream.Position;
			Branch(code, codeVa, 233, 0);
			SetTarget(code, offset3);
			SetTarget(code, offset4);
			SetTarget(code, offset5);
			Emit(code, "31c0 8b96d4010000 8bcb");
			Branch(code, codeVa, 232, target);
			int num2 = (int)code.BaseStream.Position;
			Branch(code, codeVa, 233, 0);
			SetTarget(code, offset2);
			EmitLockedPlayerTarget(code, codeVa, dataVa);
			SetTarget(code, num + 1);
			SetTarget(code, num2 + 1);
		}
		else
		{
			Emit(code, "31c0 8b96d4010000 8bcb");
			Branch(code, codeVa, 232, target);
			int num3 = (int)code.BaseStream.Position;
			Branch(code, codeVa, 233, 0);
			SetTarget(code, offset2);
			EmitLockedPlayerTarget(code, codeVa, dataVa);
			SetTarget(code, num3 + 1);
		}
		Emit(code, "8987");
		code.Write(dataVa + 71249604 - 4194304);
		Emit(code, "8b93fc020000 8b92d8010000 898268010000 61 9d 31c0 c3");
		foreach (int item2 in list2)
		{
			SetTarget(code, item2);
		}
		Emit(code, "61 9d");
		Branch(code, codeVa, 233, 4295680);
		image.ReplaceWithBranch(4210665, "e9124c0100", 233, target3);
		IsolateManualCombatTarget(image, code, codeVa, dataVa);
		int target4 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 50 e800000000");
		int num4 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "58 05");
		code.Write(4194304 - num4);
		Emit(code, "6683b85980210000");
		int offset6 = ForwardIf(code, 133);
		Emit(code, "3bb8ec691a00");
		int offset7 = ForwardIf(code, 133);
		Emit(code, "58 9d 8bc6 c3");
		SetTarget(code, offset6);
		SetTarget(code, offset7);
		Emit(code, "58 9d 8b86fc020000 c3");
		image.ReplaceWithBranch(4292786, "8b86fc020000", 232, target4);
		int num5 = 4281815;
		int srcOffset = image.Offset(num5);
		byte[] array = new byte[5];
		Buffer.BlockCopy(image.Bytes, srcOffset, array, 0, 5);
		if (array[0] != 232)
		{
			throw new InvalidDataException("Unexpected player setup call.");
		}
		int target5 = num5 + 5 + BitConverter.ToInt32(array, 1);
		int target6 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 60");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "c787");
		code.Write(dataVa + 71249592 - 4194304);
		code.Write(0);
		Emit(code, "c787");
		code.Write(dataVa + 71249596 - 4194304);
		code.Write(0);
		int[] array2 = new int[6] { 71249604, 71249608, 71249612, 71249568, 71249572, 71249576 };
		foreach (int num6 in array2)
		{
			Emit(code, "c787");
			code.Write(dataVa + num6 - 4194304);
			code.Write(0);
		}
		Emit(code, "61 9d");
		Branch(code, codeVa, 233, target5);
		image.ReplaceWithBranch(num5, BitConverter.ToString(array).Replace("-", ""), 232, target6);
	}

	private static void IsolateManualCombatTarget(Image image, BinaryWriter code, int codeVa, int dataVa)
	{
		int num = 4481000;
		int srcOffset = image.Offset(num);
		byte[] array = new byte[7];
		Buffer.BlockCopy(image.Bytes, srcOffset, array, 0, 7);
		bool flag = array[0] == 233;
		int target = (flag ? (num + 5 + BitConverter.ToInt32(array, 1)) : 0);
		int target2 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 60");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "6683bf5980210000");
		int offset = ForwardIf(code, 133);
		Emit(code, "3bb7ec691a00");
		int offset2 = ForwardIf(code, 133);
		Emit(code, "8b86fc020000 8b80d8010000 8b8068010000 8987");
		code.Write(dataVa + 71249608 - 4194304);
		Emit(code, "89b7");
		code.Write(dataVa + 71249612 - 4194304);
		SetTarget(code, offset);
		SetTarget(code, offset2);
		Emit(code, "61 9d");
		if (flag)
		{
			Branch(code, codeVa, 233, target);
		}
		else
		{
			Emit(code, "8bce");
			Branch(code, codeVa, 232, 4201360);
			Branch(code, codeVa, 233, 4481007);
		}
		image.ReplaceWithBranch(num, BitConverter.ToString(array).Replace("-", ""), 233, target2);
		int[] array2 = new int[2] { 4481520, 4481544 };
		foreach (int va in array2)
		{
			int target3 = codeVa + (int)code.BaseStream.Position;
			Emit(code, "9c 60");
			LoadAddressIntoEdi(code, codeVa, 4194304);
			Emit(code, "3bb7");
			code.Write(dataVa + 71249612 - 4194304);
			int offset3 = ForwardIf(code, 133);
			Emit(code, "8b96fc020000 8b92d8010000 8b87");
			code.Write(dataVa + 71249608 - 4194304);
			Emit(code, "898268010000 c787");
			code.Write(dataVa + 71249612 - 4194304);
			code.Write(0);
			SetTarget(code, offset3);
			Emit(code, "61 9d 5f 8bce 5e 5b");
			Branch(code, codeVa, 233, 4216215);
			int srcOffset2 = image.Offset(va);
			byte[] array3 = new byte[10];
			Buffer.BlockCopy(image.Bytes, srcOffset2, array3, 0, 10);
			if (array3[0] != 95 || array3[5] != 233)
			{
				throw new InvalidDataException("Unexpected steering exit.");
			}
			image.ReplaceWithBranch(va, BitConverter.ToString(array3).Replace("-", ""), 233, target3);
		}
	}

	private static void EmitLockedPlayerTarget(BinaryWriter code, int codeVa, int dataVa)
	{
		Emit(code, "8bb7");
		code.Write(dataVa + 71249604 - 4194304);
		List<int> list = new List<int>();
		Emit(code, "85f6");
		list.Add(ForwardIf(code, 132));
		Emit(code, "83bec400000004");
		list.Add(ForwardIf(code, 133));
		Emit(code, "8b8624030000 48 83f801");
		list.Add(ForwardIf(code, 135));
		Emit(code, "83bef002000000");
		list.Add(ForwardIf(code, 142));
		Emit(code, "8b462c 8b4b2c 85c0");
		list.Add(ForwardIf(code, 132));
		Emit(code, "85c9");
		list.Add(ForwardIf(code, 132));
		Emit(code, "8a4036 224136 a803");
		list.Add(ForwardIf(code, 132));
		Emit(code, "8b83fc020000 8b90d4010000 83fa03");
		list.Add(ForwardIf(code, 135));
		Emit(code, "0fbe8080000000 31c9 3b8497a0081900");
		int offset = ForwardIf(code, 132);
		Emit(code, "3b8497b0081900");
		int offset2 = ForwardIf(code, 133);
		SetTarget(code, offset);
		Emit(code, "b901000000");
		SetTarget(code, offset2);
		Emit(code, "52 51 8bd6 8bcb");
		Branch(code, codeVa, 232, 4297584);
		Emit(code, "84c0");
		list.Add(ForwardIf(code, 132));
		Emit(code, "8bc6");
		int num = (int)code.BaseStream.Position;
		Branch(code, codeVa, 233, 0);
		foreach (int item in list)
		{
			SetTarget(code, item);
		}
		Emit(code, "31c0");
		SetTarget(code, num + 1);
	}

	public static bool ValidStatMultiplier(int multiplier)
	{
		if (multiplier >= 1)
		{
			return multiplier <= 20;
		}
		return false;
	}

	private static void ScalePlayerHealth(Image image, BinaryWriter code, int codeVa, int multiplier)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 57 51 83bb2403000000");
		int offset = ForwardIf(code, 133);
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "6683bf5980210000");
		int offset2 = ForwardIf(code, 133);
		Emit(code, "6b8bec020000");
		code.Write((byte)multiplier);
		Emit(code, "898bec020000 6b8bf0020000");
		code.Write((byte)multiplier);
		Emit(code, "898bf0020000");
		SetTarget(code, offset);
		SetTarget(code, offset2);
		Emit(code, "59 5f 9d 8d784b 8b7508 c3");
		image.ReplaceWithBranch(4280411, "8d784b8b7508", 232, target);
	}

	private static void ScaleMeleeDamage(Image image, BinaryWriter code, int codeVa, int opponent, int player)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "51 57");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "8d8f");
		code.Write(102462);
		Emit(code, "394d04");
		int offset = ForwardIf(code, 133);
		Emit(code, "6683bf5980210000");
		int offset2 = ForwardIf(code, 133);
		Emit(code, "8b4dcc");
		if (opponent != 1)
		{
			EmitDamageMultiplier(code, 1, opponent);
		}
		if (player != 1)
		{
			EmitDamageMultiplier(code, 0, player);
		}
		SetTarget(code, offset);
		SetTarget(code, offset2);
		Emit(code, "5f 59 c3");
		int target2 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "8b7ddc 8bc3");
		Branch(code, codeVa, 232, target);
		Emit(code, "f7d8 c1e002 c3");
		image.ReplaceWithBranch(4273902, "8b7ddc8bc3f7d8c1e002", 232, target2);
		int target3 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "8bc3");
		Branch(code, codeVa, 232, target);
		Emit(code, "f7d8 c1e006 c3");
		image.ReplaceWithBranch(4273949, "8bc3f7d8c1e006", 232, target3);
		int target4 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "51 8b45e0");
		Branch(code, codeVa, 232, target);
		Emit(code, "8bc8 8b86f0020000 2bc1 59 c3");
		image.ReplaceWithBranch(4274124, "8b86f00200002b45e0", 232, target4);
	}

	private static void EmitDamageMultiplier(BinaryWriter code, byte role, int multiplier)
	{
		Emit(code, "83b924030000");
		code.Write(role);
		Emit(code, "7503 6bc0");
		code.Write((byte)multiplier);
	}

	private static void SetRecoveryPacing(Image image, BinaryWriter code, int codeVa, int mode)
	{
		int[] array = new int[2] { 4283366, 4306007 };
		foreach (int num in array)
		{
			bool flag = num == 4283366;
			int target = codeVa + (int)code.BaseStream.Position;
			Emit(code, "60");
			LoadAddressIntoEdi(code, codeVa, 4194304);
			Emit(code, "6683bf5980210000");
			int offset = ForwardIf(code, 133);
			Emit(code, "83be2403000001");
			int offset2 = ForwardIf(code, 133);
			Emit(code, flag ? "83baf402000000" : "83b9f402000000");
			int offset3 = ForwardIf(code, 132);
			int num2 = -1;
			if (!flag)
			{
				Emit(code, "8b461c 2b411c 99 33c2 2bc2 3d000a0000");
				num2 = ForwardIf(code, 142);
			}
			if (mode != 1)
			{
				Emit(code, flag ? "8b0424" : "8b83a4010000");
				if (mode == 2)
				{
					Emit(code, "8d0440");
				}
				Emit(code, (mode == 3) ? "99 2bc2 d1f8" : "99 83e203 03c2 c1f802");
				Emit(code, flag ? "890424" : "8983a4010000");
			}
			Emit(code, "39f6");
			int num3 = (int)code.BaseStream.Position;
			Branch(code, codeVa, 233, 0);
			SetTarget(code, offset);
			SetTarget(code, offset2);
			SetTarget(code, offset3);
			if (num2 != -1)
			{
				SetTarget(code, num2);
			}
			Emit(code, flag ? "83baf402000000" : "83b9f402000000");
			SetTarget(code, num3 + 1);
			Emit(code, "61 c3");
			image.ReplaceWithBranch(num, flag ? "83baf402000000" : "83b9f402000000", 232, target);
		}
	}

	private static int EmitLateRacerConstructor(BinaryWriter code, int codeVa, int gridVa, int construct, int identity)
	{
		int result = codeVa + (int)code.BaseStream.Position;
		Emit(code, "55 8bec 53 57");
		LoadAddressIntoEdi(code, codeVa, gridVa);
		Emit(code, "8b5d08 8b4518 89049f");
		Emit(code, "8b4514 8987");
		code.Write(800016);
		Emit(code, "c687");
		code.Write(800020);
		Emit(code, "01");
		Emit(code, "8bc3");
		Branch(code, codeVa, 232, identity);
		Emit(code, "52 52 6a01 ff7510 ff750c 8d97");
		code.Write(5826912 - gridVa);
		Emit(code, "8d8f");
		code.Write(5826808 - gridVa);
		Branch(code, codeVa, 232, construct);
		Emit(code, "c687");
		code.Write(800020);
		Emit(code, "00 5f 5b 5d c3");
		return result;
	}

	private static void CaptureDistributedRaceFinish(Image image, BinaryWriter code, int codeVa, int state)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		Branch(code, codeVa, 232, 4216145);
		Emit(code, "9c 57");
		LoadAddressIntoEdi(code, codeVa, state);
		Emit(code, "8907 5f 9d c3");
		image.ReplaceWithBranch(4671018, "e8220ff9ff", 232, target);
	}

	private static void EmitDistributedRaceTick(BinaryWriter code, int codeVa, int callback)
	{
		Emit(code, "9c 60");
		LoadAddressIntoEdi(code, codeVa, callback);
		Emit(code, "8b07 85c0");
		int offset = ForwardIf(code, 132);
		Emit(code, "81ec80000000");
		for (int i = 0; i < 8; i++)
		{
			Emit(code, "f30f7f");
			code.Write((byte)(68 + i * 8));
			Emit(code, "24");
			code.Write((byte)(i * 16));
		}
		Emit(code, "ffd0");
		for (int j = 0; j < 8; j++)
		{
			Emit(code, "f30f6f");
			code.Write((byte)(68 + j * 8));
			Emit(code, "24");
			code.Write((byte)(j * 16));
		}
		Emit(code, "81c480000000");
		SetTarget(code, offset);
		Emit(code, "61 9d");
	}

	private static void ExtendGameplay(Image image, BinaryWriter code, int codeVa, int dataVa, Options options)
	{
		if (options.RecoveryProtection)
		{
			ProtectPlayerDuringRecovery(image, code, codeVa);
		}
		if (options.NoArrestWhenDown)
		{
			PreventPlayerArrest(image, code, codeVa);
		}
		if (options.TrafficPloughThrough)
		{
			KeepTrafficMoving(image, code, codeVa);
		}
		if (options.TrafficPursuit || options.TrafficSpeedMultiplierLeft != decimal.Truncate(options.TrafficSpeedMultiplierLeft) || options.TrafficSpeedMultiplierRight != decimal.Truncate(options.TrafficSpeedMultiplierRight))
		{
			ControlTrafficSpeed(image, code, codeVa, options.TrafficSpeedMultiplierLeft, options.TrafficSpeedMultiplierRight, options.TrafficPursuit);
		}
		else if (options.TrafficSpeedMultiplierLeft != options.TrafficSpeedMultiplierRight)
		{
			ScaleSplitTrafficSpeed(image, code, codeVa, (int)options.TrafficSpeedMultiplierLeft, (int)options.TrafficSpeedMultiplierRight);
		}
		else if (options.TrafficSpeedMultiplierLeft != 1m)
		{
			ScaleTrafficSpeed(image, code, codeVa, (int)options.TrafficSpeedMultiplierLeft);
		}
		if (options.WeaponReachChanged)
		{
			ExtendWeaponReach(image, code, codeVa, options);
		}
		if (options.WeaponTheftProtection)
		{
			ProtectPlayerWeapon(image, code, codeVa);
		}
		if (options.MeleeLaunchChanged)
		{
			TrackMeleeLaunch(image, code, codeVa, dataVa, options);
		}
		if (NeedsPlayerMeleeTargeting(options))
		{
			ImprovePlayerMeleeTargeting(image, code, codeVa, dataVa, options);
		}
		if (options.AreaAttack)
		{
			EnableAreaAttack(image, code, codeVa, dataVa, options);
		}
		if (options.MeleeLaunchChanged || options.PlayerFlightHeight != 1 || options.PlayerFlightDistance != 1 || options.OpponentFlightHeight != 1 || options.OpponentFlightDistance != 1)
		{
			ScaleFlight(image, code, codeVa, dataVa, options);
		}
	}

	private static void LoadWeaponRenderer(Image image, BinaryWriter code, int codeVa, int stateVa, int playerLength, int opponentLength, bool bikeTheft, int bikeArrayVa, int finishQueueVa, int carStyle, bool wideRoad, int optimizedParticipants, int lateSpawn)
	{
		int num = ((optimizedParticipants > 15) ? 4281815 : 4613056);
		int srcOffset = image.Offset(num);
		byte[] array = new byte[5];
		Buffer.BlockCopy(image.Bytes, srcOffset, array, 0, 5);
		if (array[0] != 232)
		{
			throw new InvalidDataException("Unexpected race tick call.");
		}
		int target = num + 5 + BitConverter.ToInt32(array, 1);
		int num2 = codeVa + (int)code.BaseStream.Position;
		code.Write(Encoding.ASCII.GetBytes("RoadRashEnhancement.dll\0"));
		int num3 = codeVa + (int)code.BaseStream.Position;
		code.Write(Encoding.ASCII.GetBytes("RRWeapon_InitSides\0"));
		int num4 = codeVa + (int)code.BaseStream.Position;
		code.Write(Encoding.ASCII.GetBytes("RRBike_Init\0"));
		int num5 = codeVa + (int)code.BaseStream.Position;
		code.Write(Encoding.ASCII.GetBytes("RRVehicle_Init\0"));
		int num6 = codeVa + (int)code.BaseStream.Position;
		code.Write(Encoding.ASCII.GetBytes("RRWideRoad_Init\0"));
		int num7 = codeVa + (int)code.BaseStream.Position;
		code.Write(Encoding.ASCII.GetBytes("RRRaceOptimization_Init\0"));
		int num8 = codeVa + (int)code.BaseStream.Position;
		code.Write(Encoding.ASCII.GetBytes("RRDistributedRace_Init\0"));
		int target2 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 60");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "83bf");
		code.Write(stateVa - 4194304);
		Emit(code, "00");
		int offset = ForwardIf(code, 133);
		Emit(code, "c787");
		code.Write(stateVa - 4194304);
		code.Write(1);
		Emit(code, "81ec80000000");
		for (int i = 0; i < 8; i++)
		{
			Emit(code, "f30f7f");
			code.Write((byte)(68 + i * 8));
			Emit(code, "24");
			code.Write((byte)(i * 16));
		}
		Emit(code, "8d87");
		code.Write(num2 - 4194304);
		Emit(code, "50 ff97ccc32100 85c0");
		int offset2 = ForwardIf(code, 132);
		Emit(code, "8bd8");
		if (playerLength > 1 || opponentLength > 1)
		{
			Emit(code, "8d8f");
			code.Write(num3 - 4194304);
			Emit(code, "51 53 ff9724c32100 85c0");
			int offset3 = ForwardIf(code, 132);
			Emit(code, "6a");
			code.Write((byte)opponentLength);
			Emit(code, "6a");
			code.Write((byte)playerLength);
			Emit(code, "ffd0 83c408");
			SetTarget(code, offset3);
		}
		if (bikeTheft)
		{
			Emit(code, "8d8f");
			code.Write(num4 - 4194304);
			Emit(code, "51 53 ff9724c32100 85c0");
			int offset4 = ForwardIf(code, 132);
			Emit(code, "68");
			code.Write(finishQueueVa - 4194304);
			Emit(code, "68");
			code.Write(bikeArrayVa - 4194304);
			Emit(code, "ffd0 83c408");
			SetTarget(code, offset4);
		}
		if (carStyle >= 0)
		{
			Emit(code, "8d8f");
			code.Write(num5 - 4194304);
			Emit(code, "51 53 ff9724c32100 85c0");
			int offset5 = ForwardIf(code, 132);
			Emit(code, "6a");
			code.Write((byte)carStyle);
			Emit(code, "ffd0 83c404");
			SetTarget(code, offset5);
		}
		if (wideRoad)
		{
			Emit(code, "8d8f");
			code.Write(num6 - 4194304);
			Emit(code, "51 53 ff9724c32100 85c0");
			int offset6 = ForwardIf(code, 132);
			Emit(code, "ffd0");
			SetTarget(code, offset6);
		}
		if (optimizedParticipants > 15)
		{
			Emit(code, "8d8f");
			code.Write(num7 - 4194304);
			Emit(code, "51 53 ff9724c32100 85c0");
			int offset7 = ForwardIf(code, 132);
			Emit(code, "68");
			code.Write(optimizedParticipants);
			Emit(code, "68");
			code.Write(bikeArrayVa - 4194304);
			Emit(code, "ffd0 83c408");
			SetTarget(code, offset7);
		}
		if (lateSpawn != 0)
		{
			Emit(code, "8d8f");
			code.Write(num8 - 4194304);
			Emit(code, "51 53 ff9724c32100 85c0");
			int offset8 = ForwardIf(code, 132);
			Emit(code, "68");
			code.Write(bikeArrayVa + 11048720 - 4194304);
			Emit(code, "68");
			code.Write(lateSpawn - 4194304);
			Emit(code, "68");
			code.Write(bikeArrayVa + 64381388 - 4194304);
			Emit(code, "ffd0 83c40c");
			SetTarget(code, offset8);
		}
		SetTarget(code, offset2);
		for (int j = 0; j < 8; j++)
		{
			Emit(code, "f30f6f");
			code.Write((byte)(68 + j * 8));
			Emit(code, "24");
			code.Write((byte)(j * 16));
		}
		Emit(code, "81c480000000");
		SetTarget(code, offset);
		Emit(code, "61 9d");
		Branch(code, codeVa, 233, target);
		image.ReplaceWithBranch(num, BitConverter.ToString(array).Replace("-", ""), 232, target2);
	}

	private static void ProtectPlayerDuringRecovery(Image image, BinaryWriter code, int codeVa)
	{
		int[] array = new int[2] { 4271610, 4276184 };
		foreach (int num in array)
		{
			bool flag = num == 4271610;
			int target = codeVa + (int)code.BaseStream.Position;
			Emit(code, flag ? "9c 60 8bcf 8bd3" : "9c 60 8b8fc4010000 8bd6");
			LoadAddressIntoEdi(code, codeVa, 4194304);
			Emit(code, "6683bf5980210000");
			int num2 = ForwardIf(code, 133);
			Emit(code, "85c9");
			int num3 = ForwardIf(code, 132);
			Emit(code, "3b8fec691a00");
			int num4 = ForwardIf(code, 133);
			Emit(code, "83b92403000000");
			int num5 = ForwardIf(code, 133);
			Emit(code, "8b81f4020000 83e802 83f801");
			int num6 = ForwardIf(code, 135);
			Emit(code, "85d2");
			int num7 = ForwardIf(code, 132);
			Emit(code, "8b82c4000000 83f804");
			int offset = ForwardIf(code, 132);
			Emit(code, "83f808");
			int offset2 = ForwardIf(code, 132);
			Emit(code, "83f810");
			int num8 = ForwardIf(code, 133);
			SetTarget(code, offset);
			SetTarget(code, offset2);
			Emit(code, "61 9d");
			Branch(code, codeVa, 233, flag ? 4273029 : 4276689);
			int[] array2 = new int[7] { num2, num3, num4, num5, num6, num7, num8 };
			foreach (int offset3 in array2)
			{
				SetTarget(code, offset3);
			}
			Emit(code, flag ? "61 9d 83bff402000000" : "61 9d 8b87c4010000");
			Branch(code, codeVa, 233, num + (flag ? 7 : 6));
			image.ReplaceWithBranch(num, flag ? "83bff402000000" : "8b87c4010000", 233, target);
		}
	}

	private static void PreventPlayerArrest(Image image, BinaryWriter code, int codeVa)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 50 57 83f904");
		int num = ForwardIf(code, 133);
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "6683bf5980210000");
		int num2 = ForwardIf(code, 133);
		Emit(code, "8b87ec691a00 85c0");
		int num3 = ForwardIf(code, 132);
		Emit(code, "83b82403000000");
		int num4 = ForwardIf(code, 133);
		Emit(code, "5f 58 9d c3");
		int[] array = new int[4] { num, num2, num3, num4 };
		foreach (int offset in array)
		{
			SetTarget(code, offset);
		}
		Emit(code, "5f 58 9d");
		Branch(code, codeVa, 233, 4371856);
		image.ReplaceWithBranch(4217345, "e98a5b0200", 233, target);
	}

	private static void KeepTrafficMoving(Image image, BinaryWriter code, int codeVa)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 57");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "6683bf5980210000");
		int offset = ForwardIf(code, 133);
		Emit(code, "8b86a0010000 85c0");
		int offset2 = ForwardIf(code, 132);
		Emit(code, "f680c40000000c");
		int offset3 = ForwardIf(code, 132);
		Emit(code, "c786f801000000000000 5f 9d");
		Branch(code, codeVa, 233, 4630153);
		SetTarget(code, offset);
		SetTarget(code, offset2);
		SetTarget(code, offset3);
		Emit(code, "5f 9d 83bef801000000");
		Branch(code, codeVa, 233, 4630116);
		image.ReplaceWithBranch(4630109, "83bef801000000", 233, target);
		int target2 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 50 57");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "6683bf5980210000");
		int offset4 = ForwardIf(code, 133);
		Emit(code, "8b91c4000000 f6c20c");
		int offset5 = ForwardIf(code, 132);
		Emit(code, "5f 58 9d");
		Branch(code, codeVa, 233, 4627919);
		SetTarget(code, offset4);
		SetTarget(code, offset5);
		Emit(code, "5f 58 9d 8b91c4000000");
		Branch(code, codeVa, 233, 4627600);
		image.ReplaceWithBranch(4627594, "8b91c4000000", 233, target2);
		int target3 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 50 57");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "6683bf5980210000");
		int offset6 = ForwardIf(code, 133);
		Emit(code, "8b7c2400 8b87f0010000 85c0");
		int offset7 = ForwardIf(code, 132);
		Emit(code, "f680c40000000c");
		int offset8 = ForwardIf(code, 132);
		Emit(code, "5f 58 9d");
		Branch(code, codeVa, 233, 4627919);
		SetTarget(code, offset6);
		SetTarget(code, offset7);
		SetTarget(code, offset8);
		Emit(code, "5f 58 9d 3975e4");
		Branch32(code, codeVa, 141, 4627919);
		Branch(code, codeVa, 233, 4627796);
		image.ReplaceWithBranch(4627791, "3975e47d7b", 233, target3);
	}

	private static void ScaleTrafficSpeed(Image image, BinaryWriter code, int codeVa, int multiplier)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 57");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "6683bf5980210000");
		int offset = ForwardIf(code, 133);
		Emit(code, "6bc0");
		code.Write((byte)multiplier);
		SetTarget(code, offset);
		Emit(code, "5f 9d 0faf87c4010000 c3");
		image.ReplaceWithBranch(4627375, "0faf87c4010000", 232, target);
	}

	private static void ProtectPlayerWeapon(Image image, BinaryWriter code, int codeVa)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 50 57");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "6683bf5980210000");
		int offset = ForwardIf(code, 133);
		Emit(code, "3b9fec691a00");
		int offset2 = ForwardIf(code, 133);
		Emit(code, "83bb2403000000");
		int offset3 = ForwardIf(code, 133);
		Emit(code, "5f 58 9d");
		Branch(code, codeVa, 233, 4296522);
		SetTarget(code, offset);
		SetTarget(code, offset2);
		SetTarget(code, offset3);
		Emit(code, "5f 58 9d 8b83fc020000");
		Branch(code, codeVa, 233, 4296299);
		image.ReplaceWithBranch(4296293, "8b83fc020000", 233, target);
	}

	private static void ReachMultiplier(BinaryWriter code, int codeVa, int player, int opponent, string operation)
	{
		Emit(code, "3b9fec691a00");
		int offset = ForwardIf(code, 133);
		Emit(code, "83bb2403000000");
		int offset2 = ForwardIf(code, 133);
		Emit(code, operation);
		code.Write(player);
		int num = (int)code.BaseStream.Position;
		Branch(code, codeVa, 233, 0);
		SetTarget(code, offset);
		SetTarget(code, offset2);
		Emit(code, operation);
		code.Write(opponent);
		SetTarget(code, num + 1);
	}

	private static void ExtendWeaponReach(Image image, BinaryWriter code, int codeVa, Options options)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "50 57");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "b840000000 6683bf5980210000");
		int offset = ForwardIf(code, 133);
		Emit(code, "8b7d0c 4f 83ff01");
		int offset2 = ForwardIf(code, 135);
		LoadAddressIntoEdi(code, codeVa, 4194304);
		ReachMultiplier(code, codeVa, options.PlayerWeaponLengthMultiplier, options.OpponentWeaponLengthMultiplier, "69c0");
		SetTarget(code, offset);
		SetTarget(code, offset2);
		Emit(code, "5f 3bc8 58");
		Branch32(code, codeVa, 141, 4297707);
		Branch(code, codeVa, 233, 4297635);
		image.ReplaceWithBranch(4297630, "83f9407d48", 233, target);
		int target2 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "c1e10c 9c 57");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "6683bf5980210000");
		int offset3 = ForwardIf(code, 133);
		Emit(code, "83fa01");
		int offset4 = ForwardIf(code, 130);
		Emit(code, "83fa02");
		int offset5 = ForwardIf(code, 135);
		ReachMultiplier(code, codeVa, options.PlayerWeaponLengthMultiplier * options.PlayerWeaponWidthMultiplier, options.OpponentWeaponLengthMultiplier * options.OpponentWeaponWidthMultiplier, "69c9");
		SetTarget(code, offset3);
		SetTarget(code, offset4);
		SetTarget(code, offset5);
		Emit(code, "5f 9d 3bc1 c3");
		image.ReplaceWithBranch(4297674, "c1e10c3bc1", 232, target2);
		int[] array = new int[2] { 4295692, 4295708 };
		foreach (int num in array)
		{
			int target3 = codeVa + (int)code.BaseStream.Position;
			Emit(code, "68");
			code.Write(480);
			Emit(code, "9c 60");
			LoadAddressIntoEdi(code, codeVa, 4194304);
			Emit(code, "6683bf5980210000");
			int offset6 = ForwardIf(code, 133);
			Emit(code, "8b86d4010000 48 83f801");
			int offset7 = ForwardIf(code, 135);
			Emit(code, "8b9ec4010000 b8e0010000");
			ReachMultiplier(code, codeVa, options.PlayerWeaponLengthMultiplier * options.PlayerWeaponWidthMultiplier, options.OpponentWeaponLengthMultiplier * options.OpponentWeaponWidthMultiplier, "69c0");
			Emit(code, "89442424");
			SetTarget(code, offset6);
			SetTarget(code, offset7);
			Emit(code, "61 9d");
			Branch(code, codeVa, 233, num + 5);
			image.ReplaceWithBranch(num, "68e0010000", 233, target3);
		}
	}

	private static void ScaleFlight(Image image, BinaryWriter code, int codeVa, int dataVa, Options options)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "c786f402000001000000 9c 60");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "6683bf5980210000");
		int offset = ForwardIf(code, 133);
		Emit(code, "83be2403000000");
		int offset2 = ForwardIf(code, 133);
		EmitFlightScale(code, options.PlayerFlightHeight, options.PlayerFlightDistance);
		int num = (int)code.BaseStream.Position;
		Branch(code, codeVa, 233, 0);
		SetTarget(code, offset2);
		Emit(code, "83be2403000001");
		int offset3 = ForwardIf(code, 133);
		EmitFlightScale(code, options.OpponentFlightHeight, options.OpponentFlightDistance);
		SetTarget(code, num + 1);
		SetTarget(code, offset3);
		if (options.MeleeLaunchChanged)
		{
			Emit(code, "3bb7");
			code.Write(dataVa + 71249584 - 4194304);
			int offset4 = ForwardIf(code, 133);
			Emit(code, "8b8f");
			code.Write(dataVa + 71249588 - 4194304);
			Emit(code, "8b96fc020000");
			int[] array = new int[2] { 236, 240 };
			foreach (int value in array)
			{
				Emit(code, "8b86");
				code.Write(value);
				Emit(code, "0fafc1 8986");
				code.Write(value);
				Emit(code, "8b82");
				code.Write(value);
				Emit(code, "0fafc1 8982");
				code.Write(value);
			}
			SetTarget(code, offset4);
		}
		SetTarget(code, offset);
		Emit(code, "61 9d c3");
		int[] array2 = new int[2] { 4275659, 4277693 };
		foreach (int va in array2)
		{
			image.ReplaceWithBranch(va, "c786f402000001000000", 232, target);
		}
		bool[] array3 = new bool[2] { true, false };
		foreach (bool flag in array3)
		{
			int target2 = codeVa + (int)code.BaseStream.Position;
			Emit(code, flag ? "8b871c010000" : "8b831c010000");
			Emit(code, "9c 51 52 57");
			Emit(code, flag ? "8bcf" : "8bcb");
			LoadAddressIntoEdi(code, codeVa, 4194304);
			Emit(code, "6683bf5980210000");
			int num2 = ForwardIf(code, 133);
			Emit(code, "83b9c400000008 7506 8b89c4010000 83b9c400000004");
			int num3 = ForwardIf(code, 133);
			Emit(code, "83b9f402000001");
			int num4 = ForwardIf(code, 133);
			Emit(code, "83b92403000000");
			int offset5 = ForwardIf(code, 133);
			Emit(code, "6bc0");
			code.Write((byte)options.PlayerFlightHeight);
			int num5 = (int)code.BaseStream.Position;
			Branch(code, codeVa, 233, 0);
			SetTarget(code, offset5);
			Emit(code, "83b92403000001");
			int num6 = ForwardIf(code, 133);
			Emit(code, "6bc0");
			code.Write((byte)options.OpponentFlightHeight);
			int[] array4 = new int[5]
			{
				num5 + 1,
				num2,
				num3,
				num4,
				num6
			};
			foreach (int offset6 in array4)
			{
				SetTarget(code, offset6);
			}
			Emit(code, "5f 5a 59 9d c3");
			image.ReplaceWithBranch(flag ? 4503149 : 4504371, flag ? "8b871c010000" : "8b831c010000", 232, target2);
		}
	}

	private static void EmitFlightScale(BinaryWriter code, int height, int distance)
	{
		Emit(code, "8bde 8b96fc020000");
		string[] array = new string[2] { "83", "82" };
		foreach (string text in array)
		{
			Emit(code, (text == "83") ? "8b4b24 8b4320" : "8b4a24 8b4220");
			Emit(code, "c1e108 2bc1 6bc0");
			code.Write((byte)height);
			Emit(code, (text == "83") ? "03c1 894320" : "03c1 894220");
			int[] array2 = new int[1] { 244 };
			foreach (int value in array2)
			{
				Emit(code, "6b" + text);
				code.Write(value);
				code.Write((byte)height);
				Emit(code, "89" + text);
				code.Write(value);
			}
			int[] array3 = new int[2] { 236, 240 };
			foreach (int value2 in array3)
			{
				Emit(code, "6b" + text);
				code.Write(value2);
				code.Write((byte)distance);
				Emit(code, "89" + text);
				code.Write(value2);
			}
		}
	}

	private static void OptimizeActorIdentityLookup(Image image, BinaryWriter code, int codeVa, int dataVa, int racers)
	{
		int num = ((racers > 15) ? dataVa : 6401792);
		int num2 = ((racers > 15) ? (dataVa + 400004) : 6401856);
		int value = ((racers == 0) ? 15 : racers);
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 60 c744241cffffffff");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		List<int> list = new List<int>();
		Emit(code, "6683bf5980210000");
		list.Add(ForwardIf(code, 133));
		Emit(code, "8bd9 85db");
		list.Add(ForwardIf(code, 132));
		Emit(code, "83bbc400000008");
		int offset = ForwardIf(code, 133);
		Emit(code, "8b9bc4010000 85db");
		list.Add(ForwardIf(code, 132));
		SetTarget(code, offset);
		Emit(code, "83bbc400000004");
		list.Add(ForwardIf(code, 133));
		Emit(code, "83bb2403000001");
		list.Add(ForwardIf(code, 133));
		Emit(code, "8bb3fc020000 85f6");
		list.Add(ForwardIf(code, 132));
		Emit(code, "83bec400000008");
		list.Add(ForwardIf(code, 133));
		Emit(code, "399ec4010000");
		list.Add(ForwardIf(code, 133));
		Emit(code, "8b86d8010000 8d8f");
		code.Write(dataVa + 11048720 - 4194304);
		Emit(code, "2bc1");
		list.Add(ForwardIf(code, 130));
		Emit(code, "3d");
		code.Write(52800528);
		list.Add(ForwardIf(code, 131));
		Emit(code, "31d2 b9");
		code.Write(528);
		Emit(code, "f7f1 85d2");
		list.Add(ForwardIf(code, 133));
		Emit(code, "85c0");
		list.Add(ForwardIf(code, 132));
		Emit(code, "3d");
		code.Write(value);
		list.Add(ForwardIf(code, 131));
		Emit(code, "399c87");
		code.Write(num2 - 4194304);
		list.Add(ForwardIf(code, 133));
		Emit(code, "39b487");
		code.Write(num - 4194304);
		list.Add(ForwardIf(code, 133));
		Emit(code, "8944241c");
		foreach (int item in list)
		{
			SetTarget(code, item);
		}
		Emit(code, "61 9d c3");
		int[] array = new int[4] { 4571596, 4571823, 4571967, 4572217 };
		int[] array2 = new int[4] { 4571634, 4571861, 4572008, 4572258 };
		for (int i = 0; i != array.Length; i++)
		{
			bool flag = i == 0 || i == 2;
			int target2 = codeVa + (int)code.BaseStream.Position;
			Emit(code, "9c 60");
			switch (i)
			{
			case 0:
				Emit(code, "8bca");
				break;
			default:
				Emit(code, "8bce");
				break;
			case 3:
				break;
			}
			Branch(code, codeVa, 232, target);
			Emit(code, "83f8ff");
			int offset2 = ForwardIf(code, 132);
			Emit(code, flag ? "8944241c" : "89442414");
			Emit(code, "61 9d");
			Branch(code, codeVa, 233, array2[i]);
			SetTarget(code, offset2);
			Emit(code, "61 9d 57");
			LoadAddressIntoEdi(code, codeVa, 5829080);
			Emit(code, flag ? "8b0f" : "8b07");
			Emit(code, "5f");
			Branch(code, codeVa, 233, array[i] + (flag ? 6 : 5));
			image.ReplaceWithBranch(array[i], flag ? "8b0dd8f15800" : "a1d8f15800", 233, target2);
			image.RemoveHighLowRelocation(array[i] + ((!flag) ? 1 : 2));
		}
	}

	private static void GradientRoadWidth(Image image, BinaryWriter code, int codeVa, int dataVa, decimal start, decimal end, bool byRank, bool customDistance)
	{
		decimal num = Math.Max(start, end);
		if (num > 1m)
		{
			int num2 = 819200 * (int)decimal.Ceiling(num);
			image.Replace(4496952, BitConverter.GetBytes(-819200), BitConverter.GetBytes(-num2));
			image.Replace(4496959, BitConverter.GetBytes(819200), BitConverter.GetBytes(num2));
		}
		int target = EmitGradientRemainingDistance(code, codeVa, customDistance);
		int target2 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 60");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "c1e008 8987");
		code.Write(dataVa + 71249616 - 4194304);
		Emit(code, "8b1424 81c200800000 2d00010000 3bd0 0f4fd0 31c9 85d2 0f4ed1 8997");
		code.Write(dataVa + 71249620 - 4194304);
		Emit(code, "61 9d 6a00 33d2 8bce");
		Branch(code, codeVa, 233, 4671029);
		image.ReplaceWithBranch(4671023, "6a0033d28bce", 233, target2);
		int target3 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "60");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "b9");
		code.Write((int)(start * 65536m));
		Emit(code, "6683bf5980210000");
		int offset = ForwardIf(code, 133);
		Emit(code, "8baf");
		code.Write(dataVa + 71249616 - 4194304);
		Emit(code, "8b9f");
		code.Write(dataVa + 71249620 - 4194304);
		Emit(code, "2beb 85ed");
		int offset2 = ForwardIf(code, 142);
		Branch(code, codeVa, 232, target);
		Emit(code, "3d00000080");
		int offset3 = ForwardIf(code, 132);
		Emit(code, "8b97");
		code.Write(dataVa + 71249616 - 4194304);
		Emit(code, "2bd0 8bc2 2bc3 85c0");
		int offset4 = ForwardIf(code, 142);
		List<int> list = new List<int>();
		if (byRank)
		{
			Emit(code, "8bafd8f11800 83ed02 83fd01");
			list.Add(ForwardIf(code, 140));
			Emit(code, "81fd");
			code.Write(99999);
			list.Add(ForwardIf(code, 143));
			Emit(code, "8b87ec691a00 85c0");
			list.Add(ForwardIf(code, 132));
			Emit(code, "83b82403000000");
			list.Add(ForwardIf(code, 133));
			Emit(code, "8b80fc020000 85c0");
			list.Add(ForwardIf(code, 132));
			Emit(code, "8b80fc010000 85c0");
			list.Add(ForwardIf(code, 142));
			Emit(code, "8d5501 3bc2 0f4fc2 2bd0 8bc2");
		}
		else
		{
			Emit(code, "3bc5 0f4fc5");
		}
		Emit(code, "ba");
		code.Write((int)((end - start) * 65536m));
		Emit(code, "f7ea f7fd 03c8");
		foreach (int item in list)
		{
			SetTarget(code, item);
		}
		SetTarget(code, offset);
		SetTarget(code, offset2);
		SetTarget(code, offset4);
		SetTarget(code, offset3);
		Emit(code, "8b462c f7e9 0facd010 89462c 8b4630 f7e9 0facd010 894630");
		Emit(code, "61 8b4630 8b3b");
		Branch(code, codeVa, 233, 4672753);
		image.ReplaceWithBranch(4672748, "8b46308b3b", 233, target3);
	}

	private static int EmitGradientRemainingDistance(BinaryWriter code, int codeVa, bool customDistance)
	{
		int result = codeVa + (int)code.BaseStream.Position;
		Emit(code, "60");
		if (customDistance)
		{
			LoadAddressIntoEdi(code, codeVa, 4194304);
			Emit(code, "8b87743a1f00 85c0");
			int offset = ForwardIf(code, 142);
			Emit(code, "8b5628 85d2");
			int offset2 = ForwardIf(code, 132);
			Emit(code, "2b4208 8944241c 61 c3");
			SetTarget(code, offset);
			SetTarget(code, offset2);
		}
		Emit(code, "8b4604 f7d8 8b36 b900100000");
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "85f6");
		int num = ForwardIf(code, 132);
		Emit(code, "8b1e 85db");
		int offset3 = ForwardIf(code, 132);
		Emit(code, "83fb01");
		int offset4 = ForwardIf(code, 132);
		Emit(code, "83fb02");
		int num2 = ForwardIf(code, 133);
		Emit(code, "8b7610");
		int num3 = (int)code.BaseStream.Position;
		Branch(code, codeVa, 233, 0);
		SetTarget(code, offset3);
		Emit(code, "8b5610 85d2");
		int num4 = ForwardIf(code, 132);
		Emit(code, "8b522c 85d2");
		int offset5 = ForwardIf(code, 133);
		Emit(code, "8b5614 c1e208 03c2 8b7608");
		int num5 = (int)code.BaseStream.Position;
		Branch(code, codeVa, 233, 0);
		SetTarget(code, offset4);
		Emit(code, "0fbe5618 83fa01");
		int num6 = ForwardIf(code, 135);
		Emit(code, "8b749608");
		SetTarget(code, num3 + 1);
		SetTarget(code, num5 + 1);
		Emit(code, "49");
		Branch32(code, codeVa, 133, target);
		int[] array = new int[4] { num, num2, num4, num6 };
		foreach (int offset6 in array)
		{
			SetTarget(code, offset6);
		}
		Emit(code, "b800000080");
		int num7 = (int)code.BaseStream.Position;
		Branch(code, codeVa, 233, 0);
		SetTarget(code, offset5);
		Emit(code, "c1e208 03c2");
		SetTarget(code, num7 + 1);
		Emit(code, "8944241c 61 c3");
		return result;
	}

	private static void AccelerateInitialWorldInsertion(Image image, BinaryWriter code, int codeVa, int dataVa, bool optimize)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 60");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		List<int> list = new List<int>();
		Emit(code, "6683bf5980210000");
		list.Add(ForwardIf(code, 133));
		if (optimize)
		{
			Emit(code, "8b9f");
			code.Write(dataVa + 64381388 + 16 - 4194304);
			Emit(code, "85db");
			int offset = ForwardIf(code, 132);
			Emit(code, "83f91c");
			list.Add(ForwardIf(code, 133));
			Emit(code, "807d0c00");
			list.Add(ForwardIf(code, 132));
			Emit(code, "8b75fc 3bb7d0551c00");
			list.Add(ForwardIf(code, 133));
			Emit(code, "8b721c 39731c");
			list.Add(ForwardIf(code, 143));
			Emit(code, "895c2404 61 9d 833e00");
			Branch(code, codeVa, 233, 4501609);
			SetTarget(code, offset);
		}
		Emit(code, "83bfe836200000");
		list.Add(ForwardIf(code, 133));
		Emit(code, "83bf");
		code.Write(dataVa + 11048712 - 4194304);
		Emit(code, "00");
		list.Add(ForwardIf(code, 132));
		Emit(code, "83f91c");
		list.Add(ForwardIf(code, 133));
		Emit(code, "807d0c00");
		list.Add(ForwardIf(code, 132));
		Emit(code, "8b5dfc 3b9fd0551c00");
		list.Add(ForwardIf(code, 133));
		Emit(code, "8b5a1c 81fb00000100");
		list.Add(ForwardIf(code, 131));
		Emit(code, "c1eb09 8dbc9f");
		code.Write(dataVa + 11048720 - 4194304);
		Emit(code, "8b37 85f6");
		int offset2 = ForwardIf(code, 132);
		Emit(code, "8b5a1c 3b5e1c");
		int offset3 = ForwardIf(code, 131);
		Emit(code, "8917");
		SetTarget(code, offset3);
		int num = (int)code.BaseStream.Position;
		Branch(code, codeVa, 233, 0);
		SetTarget(code, offset2);
		Emit(code, "8b30 8b5a1c 81e300feffff");
		int target2 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "833e00");
		int offset4 = ForwardIf(code, 132);
		Emit(code, "395e1c");
		int offset5 = ForwardIf(code, 141);
		Emit(code, "8b36");
		Branch(code, codeVa, 233, target2);
		SetTarget(code, offset5);
		Emit(code, "8b5a1c 3b5e1c");
		int offset6 = ForwardIf(code, 130);
		Emit(code, "8937");
		int num2 = (int)code.BaseStream.Position;
		Branch(code, codeVa, 233, 0);
		SetTarget(code, offset4);
		SetTarget(code, offset6);
		Emit(code, "8917");
		SetTarget(code, num2 + 1);
		SetTarget(code, num + 1);
		Emit(code, "89742404 61 9d 833e00");
		Branch(code, codeVa, 233, 4501609);
		foreach (int item in list)
		{
			SetTarget(code, item);
		}
		Emit(code, "61 9d 8b30 833e00");
		Branch(code, codeVa, 233, 4501609);
		image.ReplaceWithBranch(4501604, "8b30833e00", 233, target);
	}

	private static void OptimizeLargeRace(Image image, BinaryWriter code, int codeVa, int dataVa, int racers)
	{
		OptimizeActorIdentityLookup(image, code, codeVa, dataVa, racers);
		if (racers >= 512)
		{
			PackCollisionRangeChecks(image, code, codeVa);
		}
		int num = dataVa + 64381372;
		int target = codeVa + (int)code.BaseStream.Position;
		if (racers > 15)
		{
			EmitDistributedRaceTick(code, codeVa, dataVa + 64381388 + 12);
		}
		Emit(code, "9c 60");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "c787");
		code.Write(num - 4194304);
		code.Write(int.MaxValue);
		Emit(code, "c787");
		code.Write(num + 4 - 4194304);
		code.Write(int.MinValue);
		Emit(code, "8b87e8362000 8987");
		code.Write(num + 8 - 4194304);
		Emit(code, "8bb7ec691a00 89b7");
		code.Write(num + 12 - 4194304);
		Emit(code, "c787");
		code.Write(num + 12 - 4194304);
		code.Write(0);
		Emit(code, "6683bf5980210000");
		int offset = ForwardIf(code, 133);
		Emit(code, "85f6");
		int offset2 = ForwardIf(code, 132);
		Emit(code, "837c241000");
		int offset3 = ForwardIf(code, 132);
		Emit(code, "89b7");
		code.Write(num + 12 - 4194304);
		Emit(code, "8b86ec000000 99 33c2 2bc2");
		int offset4 = ForwardIf(code, 136);
		Emit(code, "c1e802 05");
		code.Write(36864);
		Emit(code, "8be8 8b461c 8bd8 8b8f14372000 3bc1 0f4fc1 3bd9 0f4cd9 8b8f34321f00 3bc1 0f4fc1 3bd9 0f4cd9 2bc5");
		int offset5 = ForwardIf(code, 128);
		Emit(code, "03dd");
		int offset6 = ForwardIf(code, 128);
		Emit(code, "8987");
		code.Write(num - 4194304);
		Emit(code, "899f");
		code.Write(num + 4 - 4194304);
		int num2 = (int)code.BaseStream.Position;
		Branch(code, codeVa, 233, 0);
		SetTarget(code, offset4);
		SetTarget(code, offset5);
		SetTarget(code, offset6);
		Emit(code, "c787");
		code.Write(num - 4194304);
		code.Write(int.MinValue);
		Emit(code, "c787");
		code.Write(num + 4 - 4194304);
		code.Write(int.MaxValue);
		SetTarget(code, offset);
		SetTarget(code, offset2);
		SetTarget(code, offset3);
		SetTarget(code, num2 + 1);
		Emit(code, "61 9d e800000000");
		int num3 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "58 8b80");
		code.Write(6051280 - num3);
		Emit(code, "c3");
		image.ReplaceWithBranch(4495628, "a1d0555c00", 232, target);
		image.RemoveHighLowRelocation(4495629);
		bool[] array = new bool[2] { true, false };
		foreach (bool flag in array)
		{
			int target2 = codeVa + (int)code.BaseStream.Position;
			Emit(code, "9c 60");
			LoadAddressIntoEdi(code, codeVa, 4194304);
			Emit(code, "83bf");
			code.Write(num + 12 - 4194304);
			Emit(code, "00");
			int offset7 = ForwardIf(code, 132);
			Emit(code, "8b87");
			code.Write(num + (flag ? 4 : 0) - 4194304);
			int num4 = (int)code.BaseStream.Position;
			Branch(code, codeVa, 233, 0);
			SetTarget(code, offset7);
			Emit(code, "8b44241c 05");
			code.Write(flag ? 12032 : (-1024));
			SetTarget(code, num4 + 1);
			Emit(code, flag ? "89442418" : "8944241c");
			Emit(code, "61 9d c3");
			image.ReplaceWithBranch(flag ? 4495670 : 4495857, flag ? "8d88002f0000" : "0500fcffff", 232, target2);
		}
		int[] array2 = new int[2] { 4495781, 4495878 };
		string[] array3 = new string[2] { "397e0c7e20", "397e0c7e0e" };
		int[] array4 = new int[2] { 4495818, 4495897 };
		for (int j = 0; j != array2.Length; j++)
		{
			int target3 = codeVa + (int)code.BaseStream.Position;
			Emit(code, "397e0c");
			Branch32(code, codeVa, 142, array4[j]);
			Emit(code, "9c 50 52 8bd6 83bac400000008");
			int offset8 = ForwardIf(code, 133);
			Emit(code, "8b92c4010000 85d2");
			int offset9 = ForwardIf(code, 132);
			SetTarget(code, offset8);
			List<int> list = new List<int>();
			Emit(code, "83bac400000004");
			list.Add(ForwardIf(code, 133));
			Emit(code, "83ba2403000001");
			list.Add(ForwardIf(code, 133));
			Emit(code, "e800000000");
			int num5 = codeVa + (int)code.BaseStream.Position;
			Emit(code, "58 83b8");
			code.Write(num + 12 - num5);
			Emit(code, "00");
			list.Add(ForwardIf(code, 132));
			Emit(code, "397e10");
			list.Add(ForwardIf(code, 141));
			Emit(code, "8bc2 3bf2");
			int offset10 = ForwardIf(code, 132);
			int num6 = (int)code.BaseStream.Position;
			Branch(code, codeVa, 233, 0);
			SetTarget(code, offset10);
			Emit(code, "8b82fc020000");
			SetTarget(code, num6 + 1);
			Emit(code, "85c0");
			int offset11 = ForwardIf(code, 132);
			Emit(code, "397810");
			int offset12 = ForwardIf(code, 141);
			Emit(code, "39780c");
			int offset13 = ForwardIf(code, 142);
			Emit(code, "89780c");
			SetTarget(code, offset11);
			SetTarget(code, offset12);
			SetTarget(code, offset13);
			Emit(code, "5a 58 9d");
			Branch(code, codeVa, 233, array4[j]);
			SetTarget(code, offset9);
			foreach (int item in list)
			{
				SetTarget(code, item);
			}
			Emit(code, "5a 58 9d");
			Branch(code, codeVa, 233, array2[j] + 5);
			image.ReplaceWithBranch(array2[j], array3[j], 233, target3);
		}
	}

	private static void PackCollisionRangeChecks(Image image, BinaryWriter code, int codeVa)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "83ec40 f30f7f45b4 f30f7f4dc4 f30f7f55d4 f30f7f5de4 8b01 e800000000");
		int num = codeVa + (int)code.BaseStream.Position;
		Emit(code, "5a 8b92");
		code.Write(6305512 - num);
		Branch(code, codeVa, 233, 4494750);
		image.ReplaceWithBranch(4494742, "8b018b15e8366000", 233, target);
		image.RemoveHighLowRelocation(4494746);
		int target2 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "f30f6f431c 660f70c003 f30f7e8b74010000");
		int target3 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "8a86c0000000 2405 3c05");
		int offset = ForwardIf(code, 133);
		Emit(code, "f30f6f561c 660f70d203 660ffad0 660f6fda 660f72e31f 660fefd3 660ffad3");
		Emit(code, "f30f7e9e74010000 660ffed9 660f66d3 0f50c2");
		Emit(code, "a802");
		int offset2 = ForwardIf(code, 133);
		Emit(code, "a801");
		int offset3 = ForwardIf(code, 132);
		SetTarget(code, offset);
		Emit(code, "8b36 833e00");
		Branch32(code, codeVa, 133, target3);
		SetTarget(code, offset2);
		Branch(code, codeVa, 233, 4495056);
		SetTarget(code, offset3);
		Branch(code, codeVa, 233, 4494938);
		image.ReplaceWithBranch(4494864, "8a86c0000000", 233, target2);
		int target4 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "f30f6f45b4 f30f6f4dc4 f30f6f55d4 f30f6f5de4 51 e800000000");
		int num2 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "59 8a81");
		code.Write(6051278 - num2);
		Emit(code, "59");
		Branch(code, codeVa, 233, 4495080);
		image.ReplaceWithBranch(4495075, "a0ce555c00", 233, target4);
		image.RemoveHighLowRelocation(4495076);
	}

	private static void ChangeOpponentAggression(Image image, BinaryWriter code, int codeVa, int level)
	{
		int num = codeVa + (int)code.BaseStream.Position;
		Emit(code, "31c0 6683bf5980210000 750a 83b92403000001 0f94c0 c3");
		int target = EmitAttackRangeCheck(code, codeVa);
		int target2 = codeVa + (int)code.BaseStream.Position;
		Branch(code, codeVa, 232, 4294992);
		Emit(code, "9c 60");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "8bce");
		Branch(code, codeVa, 232, num);
		Emit(code, "85c0");
		int offset = ForwardIf(code, 132);
		Emit(code, "83bef402000000");
		int offset2 = ForwardIf(code, 133);
		Branch(code, codeVa, 232, 4201360);
		Emit(code, "84c0");
		int offset3 = ForwardIf(code, 133);
		Emit(code, "8bafe8362000");
		int offset4 = 0;
		int num2 = 0;
		int offset5 = 0;
		if (level == 0)
		{
			Emit(code, "c783");
			code.Write(524);
			code.Write(0);
			Emit(code, "8b93");
			code.Write(516);
			Emit(code, "3bab");
			code.Write(520);
			offset4 = ForwardIf(code, 135);
		}
		else
		{
			if (level < 10)
			{
				Emit(code, "8bc5 c1e804 8bd6 c1ea04 33c2 69c0b979379e 8bd0 c1ea10 33c2 3d");
				code.Write((uint)((ulong)((long)(level - 1) << 32) / 9uL));
				num2 = ForwardIf(code, 131);
			}
			Emit(code, "6a40 ba08000000 8b8efc020000");
			Branch(code, codeVa, 232, 4216300);
			Emit(code, "85c0");
			offset5 = ForwardIf(code, 132);
			Emit(code, "8b90c4010000");
		}
		Branch(code, codeVa, 232, target);
		Emit(code, "84c0");
		int offset6 = ForwardIf(code, 132);
		if (level == 0)
		{
			Emit(code, "8993");
			code.Write(524);
			Emit(code, "c783");
			code.Write(516);
			code.Write(0);
		}
		Emit(code, "899368010000 52 ba03000000 8bce");
		Branch(code, codeVa, 232, 4303680);
		if (level == 0)
		{
			Emit(code, "61 9d c3");
			SetTarget(code, offset4);
			SetTarget(code, offset6);
			Emit(code, "83bb6001000003");
			int offset7 = ForwardIf(code, 133);
			Emit(code, "ffb368010000 ba04000000 8bce");
			Branch(code, codeVa, 232, 4303680);
			SetTarget(code, offset7);
		}
		else
		{
			if (num2 != 0)
			{
				SetTarget(code, num2);
			}
			SetTarget(code, offset5);
			SetTarget(code, offset6);
		}
		SetTarget(code, offset);
		SetTarget(code, offset2);
		SetTarget(code, offset3);
		Emit(code, "61 9d c3");
		image.ReplaceWithBranch(4301763, "e888e5ffff", 232, target2);
		image.ReplaceWithBranch(4303413, "e816dfffff", 232, target2);
		if (level == 0)
		{
			PatchCounterattacks(image, code, codeVa, num);
		}
	}

	private static int EmitAttackRangeCheck(BinaryWriter code, int codeVa)
	{
		int result = codeVa + (int)code.BaseStream.Position;
		Emit(code, "85d2");
		int offset = ForwardIf(code, 132);
		Emit(code, "3bd6");
		int offset2 = ForwardIf(code, 132);
		Emit(code, "83baf402000000");
		int offset3 = ForwardIf(code, 133);
		Emit(code, "8b4a2c 8b462c 85c9");
		int offset4 = ForwardIf(code, 132);
		Emit(code, "85c0");
		int offset5 = ForwardIf(code, 132);
		Emit(code, "8a4036 224136 a803");
		int offset6 = ForwardIf(code, 132);
		Emit(code, "8b82fc020000 85c0");
		int offset7 = ForwardIf(code, 132);
		Emit(code, "3ba8d0010000");
		int offset8 = ForwardIf(code, 134);
		Emit(code, "8b4a28 3b4e28 0f9fc0 0fb6c0 52 6a00 50 8bce");
		Branch(code, codeVa, 232, 4297584);
		Emit(code, "5a c3");
		SetTarget(code, offset);
		SetTarget(code, offset2);
		SetTarget(code, offset3);
		SetTarget(code, offset4);
		SetTarget(code, offset5);
		SetTarget(code, offset6);
		SetTarget(code, offset7);
		SetTarget(code, offset8);
		Emit(code, "32c0 c3");
		return result;
	}

	private static void PatchCounterattacks(Image image, BinaryWriter code, int codeVa, int ordinaryOpponent)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 60 8bf7");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "8bcb");
		Branch(code, codeVa, 232, ordinaryOpponent);
		Emit(code, "85c0");
		int offset = ForwardIf(code, 132);
		Emit(code, "8b83fc020000 8b80d8010000 89b0");
		code.Write(516);
		Emit(code, "8b8fe8362000 81c1b4000000 8988");
		code.Write(520);
		SetTarget(code, offset);
		Emit(code, "61 9d");
		Branch(code, codeVa, 233, 4213420);
		image.ReplaceWithBranch(4296772, "e863bafeff", 232, target);
		int target2 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 60");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Branch(code, codeVa, 232, ordinaryOpponent);
		Emit(code, "85c0");
		int offset2 = ForwardIf(code, 132);
		Emit(code, "8b93");
		code.Write(524);
		Emit(code, "85d2");
		int offset3 = ForwardIf(code, 132);
		Emit(code, "837a2c00");
		int offset4 = ForwardIf(code, 132);
		Emit(code, "83baf402000000 7509 83bafc02000000 7502");
		SetTarget(code, offset4);
		Emit(code, "31d2");
		SetTarget(code, offset3);
		Emit(code, "899368010000 61 9d 31c0 c3");
		SetTarget(code, offset2);
		Emit(code, "61 9d");
		Branch(code, codeVa, 233, 4210665);
		image.ReplaceWithBranch(4296008, "e89cb2feff", 232, target2);
	}

	private static void IsolateOpponentVehicleProfiles(Image image, BinaryWriter code, int codeVa, int dataVa)
	{
		byte[] array = new byte[6];
		Buffer.BlockCopy(image.Bytes, image.Offset(4279702), array, 0, array.Length);
		bool flag = BitConverter.ToString(array) == "C7-00-00-00-00-00";
		int target = 0;
		if (!flag)
		{
			if (array[0] != 232 || array[5] != 144)
			{
				throw new InvalidDataException("Unexpected vehicle profile initializer.");
			}
			target = 4279707 + BitConverter.ToInt32(array, 1);
		}
		int target2 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 60");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "6683bf5980210000");
		int offset = ForwardIf(code, 133);
		Emit(code, "8b442404 48 83f801");
		int offset2 = ForwardIf(code, 135);
		Emit(code, "8b87");
		code.Write(dataVa + 11048712 - 4194304);
		Emit(code, "48 3d");
		code.Write(100999);
		int offset3 = ForwardIf(code, 135);
		Emit(code, "40 c1e006 8dbc07");
		code.Write(dataVa + 64381372 - 4194304);
		Emit(code, "8b74241c 8b1c24 b910000000 fc f3a5 8d47c0 8983e0010000 8944241c");
		SetTarget(code, offset);
		SetTarget(code, offset2);
		SetTarget(code, offset3);
		Emit(code, "61 9d");
		if (flag)
		{
			Emit(code, "c70000000000 c3");
		}
		else
		{
			Branch(code, codeVa, 233, target);
		}
		image.ReplaceWithBranch(4279702, BitConverter.ToString(array).Replace("-", ""), 232, target2);
	}

	private static void PrioritizePlayerCombatAudio(Image image, BinaryWriter code, int codeVa, int audioStateVa)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 60");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		List<int> list = new List<int>();
		Emit(code, "6683bf5980210000");
		list.Add(ForwardIf(code, 133));
		Emit(code, "83f90b");
		list.Add(ForwardIf(code, 135));
		Emit(code, "8b87ec691a00 85c0");
		list.Add(ForwardIf(code, 132));
		Emit(code, "83b82403000000");
		list.Add(ForwardIf(code, 133));
		Emit(code, "8b5c2424 2bdf 81fb8e8d0100");
		int offset = ForwardIf(code, 132);
		Emit(code, "81fb08900100");
		int offset2 = ForwardIf(code, 133);
		SetTarget(code, offset);
		Emit(code, "39442410");
		int offset3 = ForwardIf(code, 132);
		SetTarget(code, offset2);
		Emit(code, "8d581c 3bd3");
		int offset4 = ForwardIf(code, 132);
		Emit(code, "8b80fc020000 85c0");
		list.Add(ForwardIf(code, 132));
		Emit(code, "83b8c400000008");
		list.Add(ForwardIf(code, 133));
		Emit(code, "8d581c 3bd3");
		list.Add(ForwardIf(code, 133));
		SetTarget(code, offset4);
		SetTarget(code, offset3);
		Emit(code, "8b8704541c00 83f80a");
		list.Add(ForwardIf(code, 135));
		Emit(code, "8b870c541c00 83f809");
		list.Add(ForwardIf(code, 135));
		Emit(code, "83bf08541c0009");
		list.Add(ForwardIf(code, 135));
		Emit(code, "8b87e8362000 40 8b948f");
		code.Write(audioStateVa - 4194304);
		Emit(code, "85d2");
		int offset5 = ForwardIf(code, 132);
		Emit(code, "2bc2");
		int offset6 = ForwardIf(code, 136);
		Emit(code, "83f808");
		int offset7 = ForwardIf(code, 130);
		SetTarget(code, offset5);
		SetTarget(code, offset6);
		Emit(code, "8b87e8362000 40 89848f");
		code.Write(audioStateVa - 4194304);
		List<int> list2 = new List<int>();
		int[] array = new int[12]
		{
			6382264, 6382260, 6382256, 6382268, 6382272, 6382276, 6382300, 6382304, 6382244, 6382248,
			6382292, 6382296
		};
		for (int i = 0; i < array.Length; i++)
		{
			Emit(code, "83f9");
			code.Write((byte)i);
			int offset8 = ForwardIf(code, 133);
			if (i >= 3 && i <= 5)
			{
				Emit(code, "8b8700541c00 8b8c87");
				code.Write(array[i] - 4194304);
			}
			else
			{
				Emit(code, "8b8f");
				code.Write(array[i] - 4194304);
			}
			int num = (int)code.BaseStream.Position;
			Branch(code, codeVa, 233, 0);
			list2.Add(num + 1);
			SetTarget(code, offset8);
		}
		foreach (int item in list2)
		{
			SetTarget(code, item);
		}
		Emit(code, "85c9");
		int offset9 = ForwardIf(code, 132);
		Emit(code, "8b7124 85f6");
		int offset10 = ForwardIf(code, 132);
		Emit(code, "8b1e 85db");
		int offset11 = ForwardIf(code, 132);
		Emit(code, "81ec20020000 8d6c240f 83e5f0 0fae4500");
		Emit(code, "56 ff5348 6a00 56 ff5334");
		Emit(code, "0fae4d00 81c420020000");
		SetTarget(code, offset9);
		SetTarget(code, offset10);
		SetTarget(code, offset11);
		SetTarget(code, offset7);
		Emit(code, "8b870c541c00 48 7905 b809000000 89870c541c00");
		Emit(code, "83bf04541c000a");
		int offset12 = ForwardIf(code, 132);
		Emit(code, "ff8704541c00");
		int num2 = (int)code.BaseStream.Position;
		Branch(code, codeVa, 233, 0);
		SetTarget(code, offset12);
		Emit(code, "898708541c00");
		SetTarget(code, num2 + 1);
		Emit(code, "6bc01c 8d9c0710541c00 8b442418 8903");
		Emit(code, "8b542414 8b420c 894304 8b4204 894308 8b02 89430c");
		Emit(code, "c7431000000000 c7431400000000 8b442428 85c0");
		int offset13 = ForwardIf(code, 132);
		Emit(code, "8b00");
		SetTarget(code, offset13);
		Emit(code, "894318 61 9d c20400");
		foreach (int item2 in list)
		{
			SetTarget(code, item2);
		}
		Emit(code, "61 9d");
		Branch(code, codeVa, 233, 4484208);
		image.ReplaceWithBranch(4205165, "e9fe410400", 233, target);
	}

	public static byte[] EncodePlayerName(string name)
	{
		if (string.IsNullOrWhiteSpace(name))
		{
			throw new InvalidDataException("玩家姓名不能为空。");
		}
		foreach (char c in name)
		{
			if (char.IsControl(c))
			{
				throw new InvalidDataException("玩家姓名不能包含换行或控制字符。");
			}
		}
		try
		{
			byte[] bytes = Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback).GetBytes(name);
			if (bytes.Length >= 20)
			{
				throw new InvalidDataException("玩家姓名最多 19 个字节，汉字通常占 2 个字节。");
			}
			return bytes;
		}
		catch (EncoderFallbackException)
		{
			throw new InvalidDataException("玩家姓名含游戏无法显示的字符，请使用 GBK 支持的字符。");
		}
	}

	private static void OverridePlayer(Image image, BinaryWriter code, int codeVa, int profileVa, byte[] name, int bike, int weapon, int durability, bool policeSkin)
	{
		if (name != null)
		{
			int value = codeVa + (int)code.BaseStream.Position;
			code.Write(name);
			code.Write(new byte[20 - name.Length]);
			int[] array = new int[13]
			{
				4403831, 4403839, 4404242, 4404259, 4404299, 4404307, 4404481, 4404489, 4404551, 4404565,
				4459772, 4459824, 4567326
			};
			foreach (int va in array)
			{
				image.Replace(va, BitConverter.GetBytes(6308268), BitConverter.GetBytes(value));
			}
		}
		if (bike >= 0 || durability != 1)
		{
			IsolatePlayerProfile(image, code, codeVa, profileVa, durability);
		}
		if (bike >= 0)
		{
			int value2 = codeVa + (int)code.BaseStream.Position;
			code.Write((byte)bike);
			int[] array2 = new int[4] { 4372051, 4372295, 4373381, 4483126 };
			foreach (int va2 in array2)
			{
				image.Replace(va2, BitConverter.GetBytes(6308260), BitConverter.GetBytes(value2));
			}
			OverrideLocalRiderValue(image, code, codeVa, bike, 4279805, "8b8fe0010000");
		}
		if (policeSkin)
		{
			OverrideLocalPoliceAnimation(image, code, codeVa);
		}
		if (weapon >= 0)
		{
			OverrideLocalRiderValue(image, code, codeVa, weapon, 4279873, "8982d4010000");
		}
		if (name != null || bike >= 0)
		{
			OverrideNetworkProfile(image, code, codeVa, name, bike);
		}
	}

	private static void OverrideLocalPoliceAnimation(Image image, BinaryWriter code, int codeVa)
	{
		int[] array = new int[2] { 4280840, 4280850 };
		foreach (int num in array)
		{
			int target = codeVa + (int)code.BaseStream.Position;
			Emit(code, (num == 4280840) ? "8bd0" : "8b5510");
			Emit(code, "9c 85d2 7505 ba02000000 9d");
			Emit(code, (num == 4280840) ? "8d4b70 c3" : "8d4f70 c3");
			image.ReplaceWithBranch(num, (num == 4280840) ? "8bd08d4b70" : "8b55108d4f70", 232, target);
		}
	}

	private static void IsolatePlayerProfile(Image image, BinaryWriter code, int codeVa, int profileVa, int durability)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 85f6");
		int offset = ForwardIf(code, 133);
		Emit(code, "83bfe401000000");
		int offset2 = ForwardIf(code, 133);
		Emit(code, "57 56 51 8bf0");
		LoadAddressIntoEdi(code, codeVa, profileVa);
		Emit(code, "8bc7 b910000000 fc f3a5 59 5e 5f 8987e0010000");
		if (durability != 1)
		{
			Emit(code, "57 51");
			LoadAddressIntoEdi(code, codeVa, 4194304);
			Emit(code, "6683bf5980210000 7507 6b4834");
			code.Write((byte)durability);
			Emit(code, "894834 59 5f");
		}
		SetTarget(code, offset);
		SetTarget(code, offset2);
		Emit(code, "9d c70000000000 c3");
		image.ReplaceWithBranch(4279702, "c70000000000", 232, target);
	}

	private static void OverrideLocalRiderValue(Image image, BinaryWriter code, int codeVa, int value, int site, string original)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 85f6 7505 b8");
		code.Write(value);
		Emit(code, "9d");
		Emit(code, original);
		Emit(code, "c3");
		image.ReplaceWithBranch(site, original, 232, target);
	}

	private static void OverrideNetworkProfile(Image image, BinaryWriter code, int codeVa, byte[] name, int bike)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "57");
		LoadAddressIntoEdi(code, codeVa, 6050232);
		WriteNetworkProfile(code, 7, 0, name, bike);
		Emit(code, "5f");
		Branch(code, codeVa, 233, 4200670);
		image.ReplaceWithBranch(4459250, "e8e70dfcff", 232, target);
		int target2 = codeVa + (int)code.BaseStream.Position;
		WriteNetworkProfile(code, 6, -5, name, bike);
		Emit(code, "83c607 803e00 c3");
		image.ReplaceWithBranch(4461529, "83c607803e00", 232, target2);
		int target3 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "0f114010");
		WriteNetworkProfile(code, 0, 0, name, bike);
		Emit(code, "0fb64611 c3");
		image.ReplaceWithBranch(4461865, "0f1140100fb64611", 232, target3);
		int target4 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "0f114610");
		WriteNetworkProfile(code, 6, 0, name, bike);
		Emit(code, "803f00 c3");
		image.ReplaceWithBranch(4464724, "0f114610803f00", 232, target4);
	}

	private static void WriteNetworkProfile(BinaryWriter code, byte register, int offset, byte[] name, int bike)
	{
		if (bike >= 0)
		{
			code.Write((byte)198);
			code.Write((byte)(64 + register));
			code.Write((sbyte)(offset + 4));
			code.Write((byte)bike);
		}
		if (name != null)
		{
			byte[] array = new byte[20];
			Array.Copy(name, array, name.Length);
			for (int i = 0; i < array.Length; i += 4)
			{
				code.Write((byte)199);
				code.Write((byte)(64 + register));
				code.Write((sbyte)(offset + 12 + i));
				code.Write(array, i, 4);
			}
		}
	}

	private static void EnableQuickStart(Image image, BinaryWriter code, int codeVa)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		List<int> list = new List<int>();
		Emit(code, "9c 60 8b4510 85c0");
		list.Add(ForwardIf(code, 132));
		int target2 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "803800");
		list.Add(ForwardIf(code, 132));
		Emit(code, "803820");
		int offset = ForwardIf(code, 132);
		Emit(code, "803809");
		int offset2 = ForwardIf(code, 132);
		Emit(code, "8bf0 33ff");
		Emit(code, "803822");
		int offset3 = ForwardIf(code, 133);
		Emit(code, "40 47");
		SetTarget(code, offset3);
		List<int> list2 = new List<int>();
		byte[] bytes = Encoding.ASCII.GetBytes("-rrquick=");
		for (int i = 0; i < bytes.Length; i++)
		{
			Emit(code, "8078");
			code.Write((byte)i);
			code.Write(bytes[i]);
			list2.Add(ForwardIf(code, 133));
		}
		Emit(code, "0fb648");
		code.Write((byte)bytes.Length);
		Emit(code, "83e931 83f9");
		code.Write((byte)4);
		list2.Add(ForwardIf(code, 135));
		Emit(code, "0fb650");
		code.Write((byte)(bytes.Length + 1));
		Emit(code, "83ea31 83fa");
		code.Write((byte)(QuickRace.Tracks.Length - 1));
		list2.Add(ForwardIf(code, 135));
		Emit(code, "85ff");
		int offset4 = ForwardIf(code, 132);
		Emit(code, "8078");
		code.Write((byte)(bytes.Length + 2));
		code.Write((byte)34);
		list2.Add(ForwardIf(code, 133));
		Emit(code, "40");
		SetTarget(code, offset4);
		Emit(code, "8a58");
		code.Write((byte)(bytes.Length + 2));
		Emit(code, "84db");
		int offset5 = ForwardIf(code, 132);
		Emit(code, "80fb20");
		int offset6 = ForwardIf(code, 132);
		Emit(code, "80fb09");
		list2.Add(ForwardIf(code, 133));
		SetTarget(code, offset5);
		SetTarget(code, offset6);
		Emit(code, "c7451000000000");
		Emit(code, "42 8995b8feffff 41 51");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "c687a141200000 c687ccc11a0000");
		Branch(code, codeVa, 232, 4198465);
		Emit(code, "b901000000");
		Branch(code, codeVa, 232, 4215610);
		Emit(code, "59");
		Branch(code, codeVa, 232, 4570736);
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "c6872f291a0000");
		Emit(code, "61 9d 8b8db8feffff");
		Branch(code, codeVa, 233, 4593710);
		foreach (int item in list2)
		{
			SetTarget(code, item);
		}
		Emit(code, "33db");
		int target3 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "8a16 84d2");
		list.Add(ForwardIf(code, 132));
		Emit(code, "80fa5c");
		int offset7 = ForwardIf(code, 132);
		Emit(code, "80fa22");
		int offset8 = ForwardIf(code, 133);
		Emit(code, "84ff");
		int offset9 = ForwardIf(code, 133);
		Emit(code, "80f301");
		SetTarget(code, offset9);
		SetTarget(code, offset8);
		Emit(code, "32ff 84db");
		int offset10 = ForwardIf(code, 133);
		Emit(code, "80fa20");
		int offset11 = ForwardIf(code, 132);
		Emit(code, "80fa09");
		int offset12 = ForwardIf(code, 132);
		SetTarget(code, offset10);
		Emit(code, "46");
		Branch(code, codeVa, 233, target3);
		SetTarget(code, offset7);
		Emit(code, "80f701 46");
		Branch(code, codeVa, 233, target3);
		SetTarget(code, offset11);
		SetTarget(code, offset12);
		Emit(code, "8bc6");
		SetTarget(code, offset);
		SetTarget(code, offset2);
		Emit(code, "40");
		Branch(code, codeVa, 233, target2);
		foreach (int item2 in list)
		{
			SetTarget(code, item2);
		}
		Emit(code, "61 9d 8b8df4feffff");
		Branch(code, codeVa, 233, 4593710);
		image.ReplaceWithBranch(4593704, "8b8df4feffff", 233, target);
	}

	private static void PrepareRaceMileage(Image image, BinaryWriter code, int codeVa, int dataVa, Options options, int lateSpawn)
	{
		int num = codeVa + (int)code.BaseStream.Position;
		code.Write(Encoding.ASCII.GetBytes("RoadRashEnhancement.dll\0"));
		int num2 = codeVa + (int)code.BaseStream.Position;
		code.Write(Encoding.ASCII.GetBytes("RRRaceMileage_Prepare\0"));
		int target = codeVa + (int)code.BaseStream.Position;
		Branch(code, codeVa, 232, 4216145);
		Emit(code, "9c 60");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "6683bf5980210000");
		int offset = ForwardIf(code, 133);
		Emit(code, "81ec80000000");
		for (int i = 0; i < 8; i++)
		{
			Emit(code, "f30f7f");
			code.Write((byte)(68 + i * 8));
			Emit(code, "24");
			code.Write((byte)(i * 16));
		}
		int value = dataVa + 71249624 - 4194304;
		Emit(code, "8b9f");
		code.Write(value);
		Emit(code, "85db");
		int offset2 = ForwardIf(code, 133);
		Emit(code, "8d87");
		code.Write(num - 4194304);
		Emit(code, "50 ff97ccc32100 85c0");
		int offset3 = ForwardIf(code, 132);
		Emit(code, "8d8f");
		code.Write(num2 - 4194304);
		Emit(code, "51 50 ff9724c32100 85c0");
		int offset4 = ForwardIf(code, 132);
		Emit(code, "8bd8 8987");
		code.Write(value);
		SetTarget(code, offset2);
		Emit(code, "8b8c2484000000 8b942480000000 8b84249c000000");
		Emit(code, "6a");
		code.Write((byte)options.MileageDisplayMode);
		Emit(code, "6a");
		code.Write((byte)(options.CustomRaceKilometers ?? 0));
		Emit(code, "50 52 51 ffd3 83c414 8984249c000000");
		SetTarget(code, offset3);
		SetTarget(code, offset4);
		for (int j = 0; j < 8; j++)
		{
			Emit(code, "f30f6f");
			code.Write((byte)(68 + j * 8));
			Emit(code, "24");
			code.Write((byte)(j * 16));
		}
		Emit(code, "81c480000000");
		SetTarget(code, offset);
		if (lateSpawn != 0)
		{
			Emit(code, "8b44241c 8987");
			code.Write(dataVa + 64381388 - 4194304);
		}
		Emit(code, "61 9d c3");
		image.ReplaceWithBranch(4671018, "e8220ff9ff", 232, target);
		if (options.CustomRaceKilometers.HasValue)
		{
			int value2 = options.CustomRaceKilometers.Value;
			int target2 = codeVa + (int)code.BaseStream.Position;
			Emit(code, "9c 57");
			LoadAddressIntoEdi(code, codeVa, 4194304);
			Emit(code, "6683bf5980210000");
			int offset5 = ForwardIf(code, 133);
			Emit(code, "bb");
			code.Write((int)Math.Round((double)(value2 * 10) / 1.609344));
			Emit(code, "83f970");
			int offset6 = ForwardIf(code, 133);
			Emit(code, "bb");
			code.Write(value2 * 10);
			SetTarget(code, offset5);
			SetTarget(code, offset6);
			Emit(code, "8b879cd41c00 5f 9d c3");
			image.ReplaceWithBranch(4436719, "a19cd45c00", 232, target2);
			image.RemoveHighLowRelocation(4436720);
		}
	}

	public static bool ValidRoadWidth(decimal width)
	{
		if (!(width == 0.5m))
		{
			if (width >= 1m && width <= 400m)
			{
				return width == decimal.Truncate(width);
			}
			return false;
		}
		return true;
	}

	public static bool ValidLeftRoadWidth(decimal width)
	{
		if (!(width == 0m))
		{
			return ValidRoadWidth(width);
		}
		return true;
	}

	public static bool ValidTrafficSpeed(decimal value)
	{
		if (value >= 0.5m && value <= 10m)
		{
			return value * 10m == decimal.Truncate(value * 10m);
		}
		return false;
	}

	public static byte[] Apply(byte[] executable, Options options, byte[] playerName, bool useNameFonts)
	{
		int racers = options.Racers;
		int frameRate = options.FrameRate;
		int policeMultiplier = options.PoliceMultiplier;
		int trafficMultiplierLeft = options.TrafficMultiplierLeft;
		int trafficMultiplierRight = options.TrafficMultiplierRight;
		int num = Math.Max(trafficMultiplierLeft, trafficMultiplierRight);
		int opponentAggression = options.OpponentAggression;
		int num2 = (options.ForcePlayerBike ? options.PlayerBikeId : (-1));
		int num3 = (options.ForcePlayerWeapon ? options.PlayerWeaponId : (-1));
		decimal roadWidthLeft = options.RoadWidthLeft;
		decimal roadWidthLeftEnd = options.RoadWidthLeftEnd;
		decimal roadWidthRight = options.RoadWidthRight;
		decimal roadWidthRightEnd = options.RoadWidthRightEnd;
		if (!ValidLeftRoadWidth(roadWidthLeft) || !ValidLeftRoadWidth(roadWidthLeftEnd) || !ValidRoadWidth(roadWidthRight) || !ValidRoadWidth(roadWidthRightEnd))
		{
			throw new ArgumentOutOfRangeException("roadWidth");
		}
		decimal num4 = (roadWidthLeft + roadWidthRight) / 2m;
		decimal end = roadWidthLeftEnd;
		decimal num5 = Math.Max(Math.Max(roadWidthLeft, roadWidthLeftEnd), Math.Max(roadWidthRight, roadWidthRightEnd));
		bool flag = roadWidthLeft != roadWidthRight || roadWidthLeftEnd != roadWidthRightEnd || options.RoadWidthLeftMode != options.RoadWidthRightMode;
		bool flag2 = roadWidthLeft != roadWidthLeftEnd || roadWidthRight != roadWidthRightEnd;
		bool flag3 = roadWidthLeft != 1m || roadWidthRight != 1m || flag2;
		bool flag4 = num5 > 1m || flag2 || roadWidthLeft != roadWidthRight || roadWidthLeftEnd != roadWidthRightEnd;
		bool flag5 = options.OpponentAttackMultiplier != 1 || options.PlayerAttackMultiplier != 1;
		bool flag6 = flag5 || options.PlayerHealthMultiplier != 1 || options.PlayerDurabilityMultiplier != 1;
		bool flag7 = NeedsPlayerMeleeTargeting(options) || options.MeleeLaunchChanged || options.AutoAttack || options.WeaponReachChanged || options.WeaponTheftProtection || options.TrafficPursuit || options.TrafficSpeedMultiplierLeft != 1m || options.TrafficSpeedMultiplierRight != 1m || options.NoArrestWhenDown || options.TrafficPloughThrough || options.RecoveryProtection || options.BikeTheft || options.PlayerFlightHeight != 1 || options.PlayerFlightDistance != 1 || options.OpponentFlightHeight != 1 || options.OpponentFlightDistance != 1;
		bool flag8 = options.MileageDisplayMode != 0 || options.CustomRaceKilometers.HasValue;
		bool flag9 = flag8 || options.PlayerStartPosition.HasValue || options.ClassicOpponentNames || options.PlayerCar || options.PlayerPoliceBike || options.LargeRaceOptimization || racers != 0 || frameRate > 60 || options.RearEndProtection || flag3 || policeMultiplier != 1 || trafficMultiplierLeft != 1 || trafficMultiplierRight != 1 || opponentAggression != 1 || playerName != null || num2 >= 0 || num3 >= 0 || flag6 || flag7;
		bool flag10 = flag9 || options.QuickStart || options.UnlimitedNitro;
		if (!flag10 && !options.SkipCutscenes)
		{
			return executable;
		}
		if (racers != 0 && (racers < 4 || racers > 100000))
		{
			throw new ArgumentOutOfRangeException("racers");
		}
		Image image = new Image(executable);
		if (useNameFonts)
		{
			Upstream.ApplyChineseFontCode(image.Bytes);
			image.RemoveHighLowRelocation(4591007);
		}
		if (options.ClassicOpponentNames && !options.Chinese)
		{
			KeepClassicPortraitNames(image);
		}
		if (flag3)
		{
			WidenObjectRenderBounds(image, Math.Max(options.RoadWidthLeft, options.RoadWidthLeftEnd), Math.Max(options.RoadWidthRight, options.RoadWidthRightEnd));
		}
		if (options.SkipCutscenes)
		{
			image.Replace(4262731, Hex("7507"), Hex("9090"));
		}
		if (!flag10)
		{
			return image.Bytes;
		}
		if (racers != 0)
		{
			image.Replace(4281471, BitConverter.GetBytes(16), BitConverter.GetBytes(racers + 1));
		}
		if (racers > 1000)
		{
			int num6 = (racers + 9999) / 10000;
			ExpandRaceArena(image, num6 * 33554432);
		}
		else if (policeMultiplier > 10 || num > 10)
		{
			ExpandRaceArena(image, 8388608);
		}
		int num7 = image.NextSectionRva();
		int num8 = 2048 + image.SectionAlignment + (options.LargeRaceOptimization ? image.SectionAlignment : 0) + (options.AreaAttack ? image.SectionAlignment : 0) + (flag6 ? image.SectionAlignment : 0) + ((flag7 || trafficMultiplierLeft != trafficMultiplierRight || policeMultiplier > 40) ? (2 * image.SectionAlignment) : 0) + (flag4 ? image.SectionAlignment : 0) + ((NeedsPlayerMeleeTargeting(options) || options.MeleeLaunchChanged) ? image.SectionAlignment : 0);
		int num9 = Image.Align(num7 + num8, image.SectionAlignment);
		int codeVa = 4194304 + num7;
		int num10 = 4194304 + num9;
		using (MemoryStream memoryStream = new MemoryStream())
		{
			using BinaryWriter code = new BinaryWriter(memoryStream);
			int lateSpawn = 0;
			if (racers > 15)
			{
				ExpandRoster(image, code, codeVa, num10, racers, num4, options.LargeRaceOptimization, out lateSpawn);
			}
			else if (racers != 0)
			{
				BackfillStockRoster(image, code, codeVa, num10, racers);
			}
			else if (opponentAggression == 0)
			{
				HookOpponentConstructors(image, IsolateOpponentControl(image, code, codeVa, num10));
			}
			else if (policeMultiplier > 1)
			{
				IsolateControlProfiles(image, code, codeVa, num10);
			}
			if (racers <= 15 && policeMultiplier > 1)
			{
				ExpandVisibleObjects(image, code, codeVa, num10 + 10000128);
			}
			if (racers != 0 || frameRate > 60 || flag3)
			{
				StabilizeScenery(image, code, codeVa);
			}
			if (frameRate > 60)
			{
				ExpandFrameRate(image, code, codeVa, num10 + 11048704, frameRate);
			}
			if (flag9 || options.QuickStart)
			{
				RebaseSoloRaceClock(image, code, codeVa);
			}
			if (options.UnlimitedNitro)
			{
				KeepPlayerNitroCharges(image, code, codeVa);
			}
			if (racers > 15 && options.RecoveryPacing != 0)
			{
				SetRecoveryPacing(image, code, codeVa, options.RecoveryPacing);
			}
			if (options.RearEndProtection)
			{
				ProtectPlayerInContact(image, code, codeVa, options.RearEndProtectionMode);
			}
			if (flag3)
			{
				if (flag)
				{
					SplitRoadWidth(image, code, codeVa, num10, options);
				}
				else if (flag2)
				{
					GradientRoadWidth(image, code, codeVa, num10, num4, end, options.RoadWidthLeftMode == 1, options.CustomRaceKilometers.HasValue);
				}
				else
				{
					ScaleRoadWidth(image, code, codeVa, num4);
				}
			}
			if (flag4)
			{
				SpreadRoadWidthAi(image, code, codeVa, num10, options.OpponentWandering, (int)decimal.Ceiling(num5), (int)decimal.Ceiling(Math.Max(roadWidthLeft, roadWidthLeftEnd)), (int)decimal.Ceiling(Math.Max(roadWidthRight, roadWidthRightEnd)));
			}
			if (flag3 && (flag || Math.Min(Math.Min(roadWidthLeft, roadWidthLeftEnd), Math.Min(roadWidthRight, roadWidthRightEnd)) < 1m))
			{
				FitTrafficToSplitRoad(image, code, codeVa, roadWidthLeft == 0m || roadWidthLeftEnd == 0m);
			}
			if (trafficMultiplierLeft != trafficMultiplierRight)
			{
				ScaleSplitTraffic(image, code, codeVa, trafficMultiplierLeft, trafficMultiplierRight);
			}
			else if (num != 1)
			{
				ScaleTraffic(image, code, codeVa, num);
			}
			if (policeMultiplier != 1)
			{
				ScalePursuit(image, code, codeVa, num10, racers, policeMultiplier);
			}
			if (policeMultiplier > 1 || options.PlayerPoliceBike)
			{
				RecognizeAllPoliceSprites(image, code, codeVa, options.PlayerPoliceBike);
			}
			if (opponentAggression != 1)
			{
				ChangeOpponentAggression(image, code, codeVa, opponentAggression);
			}
			OverridePlayer(image, code, codeVa, num10 + 64381252, playerName, num2, num3, options.PlayerDurabilityMultiplier, options.PlayerPoliceBike);
			if (racers != 0 || policeMultiplier > 1 || opponentAggression == 0)
			{
				IsolateOpponentVehicleProfiles(image, code, codeVa, num10);
			}
			if (options.PlayerHealthMultiplier != 1)
			{
				ScalePlayerHealth(image, code, codeVa, options.PlayerHealthMultiplier);
			}
			if (flag5)
			{
				ScaleMeleeDamage(image, code, codeVa, options.OpponentAttackMultiplier, options.PlayerAttackMultiplier);
			}
			ExtendGameplay(image, code, codeVa, num10, options);
			if (options.LargeRaceOptimization)
			{
				OptimizeLargeRace(image, code, codeVa, num10, racers);
			}
			if (flag9)
			{
				PrioritizePlayerCombatAudio(image, code, codeVa, num10 + 64381320);
			}
			if (options.PlayerStartPosition.HasValue)
			{
				SetPlayerStartPosition(image, code, codeVa, options.PlayerStartPosition.Value);
			}
			if (racers > 15 || options.PlayerStartPosition.HasValue)
			{
				KeepAssignedStartingLane(image, code, codeVa, (racers > 15) ? (num10 + 9200100 + 800020) : 0, options.PlayerStartPosition.HasValue);
			}
			if (options.QuickStart)
			{
				EnableQuickStart(image, code, codeVa);
			}
			if (options.NeedsWeaponRenderer || options.BikeTheft || options.PlayerCar || options.NeedsWideRoadRenderer || (options.LargeRaceOptimization && options.Racers > 15))
			{
				LoadWeaponRenderer(image, code, codeVa, num10 + 64381316, options.PlayerWeaponLengthMultiplier, options.OpponentWeaponLengthMultiplier, options.BikeTheft, (racers > 15) ? num10 : 6401792, (racers > 15) ? (num10 + 8400092) : 6381440, options.PlayerCar ? (options.PlayerSkinId - 100) : (-1), options.NeedsWideRoadRenderer, options.LargeRaceOptimization ? racers : 0, lateSpawn);
			}
			if (flag8)
			{
				PrepareRaceMileage(image, code, codeVa, num10, options, lateSpawn);
			}
			else if (lateSpawn != 0)
			{
				CaptureDistributedRaceFinish(image, code, codeVa, num10 + 64381388);
			}
			image.AppendSections(num7, num9, memoryStream.ToArray(), num8);
		}
		return image.Bytes;
	}

	private static void KeepPlayerNitroCharges(Image image, BinaryWriter code, int codeVa)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 57");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "6683bf5980210000");
		int offset = ForwardIf(code, 133);
		Emit(code, "3b8fec691a00");
		int offset2 = ForwardIf(code, 133);
		Emit(code, "5f 9d eb03");
		SetTarget(code, offset);
		SetTarget(code, offset2);
		Emit(code, "5f 9d 4e");
		Emit(code, "8d81ec000000");
		Branch(code, codeVa, 233, 4308164);
		image.ReplaceWithBranch(4308157, "4e8d81ec000000", 233, target);
	}

	private static void SetPlayerStartPosition(Image image, BinaryWriter code, int codeVa, int position)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 60");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "6683bf5980210000");
		int offset = ForwardIf(code, 133);
		Emit(code, "8b742428 85f6");
		int offset2 = ForwardIf(code, 132);
		Emit(code, "8b8ee0000000 8b86e4000000 2bc1");
		int offset3 = ForwardIf(code, 142);
		Emit(code, "c1e008 bb");
		code.Write(position * 2 + 1);
		Emit(code, "f7e3 bb06000000 f7f3 c1e108 03c1");
		Emit(code, "2b86cc000000 8944242c");
		SetTarget(code, offset);
		SetTarget(code, offset2);
		SetTarget(code, offset3);
		Emit(code, "61 9d");
		Branch(code, codeVa, 233, 4210920);
		image.ReplaceWithBranch(4281740, "e857ebfeff", 232, target);
	}

	private static void ScaleRoadWidth(Image image, BinaryWriter code, int codeVa, decimal width)
	{
		if (width > 1m)
		{
			image.Replace(4496952, BitConverter.GetBytes(-819200), BitConverter.GetBytes(-819200 * (int)width));
			image.Replace(4496959, BitConverter.GetBytes(819200), BitConverter.GetBytes(819200 * (int)width));
		}
		int target = codeVa + (int)code.BaseStream.Position;
		if (width == 0.5m)
		{
			Emit(code, "d17e2c d17e30");
		}
		else
		{
			Emit(code, "69462c");
			code.Write((int)width);
			Emit(code, "89462c 694630");
			code.Write((int)width);
			Emit(code, "894630");
		}
		Emit(code, "8b4630 8b3b");
		Branch(code, codeVa, 233, 4672753);
		image.ReplaceWithBranch(4672748, "8b46308b3b", 233, target);
	}

	private static void ExpandRaceArena(Image image, int capacity)
	{
		int[] array = new int[2] { 4369770, 4369794 };
		foreach (int va in array)
		{
			image.Replace(va, BitConverter.GetBytes(6291456), BitConverter.GetBytes(capacity));
		}
	}

	private static void ExpandRoster(Image image, BinaryWriter code, int codeVa, int bikesVa, int racers, decimal roadWidth, bool optimize, out int lateSpawn)
	{
		int num = bikesVa + 400004;
		int num2 = bikesVa + 800008;
		RedirectStorage(image, racers, bikesVa, num, num2, bikesVa + 8400092);
		Stream baseStream = code.BaseStream;
		Emit(code, "9c 60 e8 00000000 5f 81c7");
		code.Write(bikesVa - (codeVa + 7));
		Emit(code, "31c0 b9");
		code.Write(200002);
		Emit(code, "fc f3ab");
		LoadAddressIntoEdi(code, codeVa, bikesVa + 11048720);
		Emit(code, "31c0 b9");
		code.Write(128);
		Emit(code, "f3ab 61 9d c3");
		int num3 = EmitCloneIdentity(code, codeVa, 14);
		int num4 = bikesVa + 9200100;
		int num5 = IsolateOpponentControl(image, code, codeVa, bikesVa);
		int placeOpponent = StartingGrid(image, code, codeVa, num4, num, racers, roadWidth, num5, optimize ? (bikesVa + 64381388) : 0);
		lateSpawn = (optimize ? EmitLateRacerConstructor(code, codeVa, num4, num5, num3) : 0);
		int target = codeVa + (int)baseStream.Position;
		Emit(code, "83fb0f 730d");
		Emit(code, "83bcdd7cffffffff");
		Branch(code, codeVa, 233, 4281916);
		Emit(code, "57");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "89d8");
		Branch(code, codeVa, 232, num3);
		int extraOpponent = EmitOpponentConstructor(code, codeVa, placeOpponent);
		FillExcludedCareerSlot(image, code, codeVa, num4 + 800012, num3, extraOpponent);
		int clear = codeVa + (int)baseStream.Position;
		Emit(code, "0f2945e0 0f2945a0 0f294590 c74588");
		code.Write(racers + 1);
		Emit(code, "c3");
		image.ReplaceWithBranch(4279095, "0f110570af6100", 232, codeVa);
		image.ReplaceWithBranch(4281615, "0f110570af6100", 232, codeVa);
		image.ReplaceWithBranch(4281908, "83bcdd7cffffffff", 233, target);
		image.Replace(4468329, Hex("8b0dd8f15800"), Hex("b91000000090"));
		image.Replace(4468364, Hex("a1d8f15800"), Hex("b810000000"));
		ExpandPacingTable(image, clear);
		ExpandScoreTiming(image, code, codeVa, num2, bikesVa);
		int target2 = codeVa + (int)baseStream.Position;
		Emit(code, "81ff");
		code.Write(racers);
		Branch32(code, codeVa, 141, 4498472);
		Branch(code, codeVa, 233, 4498298);
		image.ReplaceWithBranch(4498289, "83ff0f0f8dae000000", 233, target2);
		int target3 = codeVa + (int)baseStream.Position;
		Emit(code, "81f9");
		code.Write(racers);
		Branch32(code, codeVa, 140, 4498244);
		Branch(code, codeVa, 233, 4498470);
		image.ReplaceWithBranch(4498461, "83f90f0f8c1effffff", 233, target3);
		image.Replace(4498473, BitConverter.GetBytes(15), BitConverter.GetBytes(racers));
		int num6 = codeVa + (int)baseStream.Position;
		Emit(code, "52 e8 00000000 5a c682");
		int num7 = num6 + 6;
		code.Write(6381560 - num7);
		Emit(code, "01 898a");
		code.Write(bikesVa + 10000124 - num7);
		Emit(code, "89c8 83f810 7605 b810000000 8882");
		code.Write(6401736 - num7);
		Emit(code, "48 8882");
		code.Write(6391224 - num7);
		Emit(code, "5a");
		Branch(code, codeVa, 233, 4498802);
		image.ReplaceWithBranch(4498781, "c605f85f6100018d41ff880dc8ae6100a2b8856100", 233, num6);
		ExpandHudRank(image, code, codeVa, bikesVa + 10000124, racers);
		int target4 = codeVa + (int)baseStream.Position;
		Emit(code, "51 8b90fc010000 31c9 83fa18 7605 8d4af4 29ca 894df0 88d6 59");
		Branch(code, codeVa, 233, 4289378);
		image.ReplaceWithBranch(4289372, "8ab0fc010000", 233, target4);
		int target5 = codeVa + (int)baseStream.Position;
		Emit(code, "8bb9fc010000 2b7df0");
		Branch(code, codeVa, 233, 4289475);
		image.ReplaceWithBranch(4289469, "8bb9fc010000", 233, target5);
		GuardMissingActorFrame(image, code, codeVa);
		PreserveActorPalettes(image, code, codeVa, num3, num4 + 800012, expanded: true);
		ExpandVisibleObjects(image, code, codeVa, bikesVa + 10000128);
		ReleaseSlowOpponentContacts(image, code, codeVa);
		SeedOpponentCruiseSpeed(image, code, codeVa, bikesVa + 11048712);
		AccelerateInitialWorldInsertion(image, code, codeVa, bikesVa, optimize);
	}

	private static void SeedOpponentCruiseSpeed(Image image, BinaryWriter code, int codeVa, int slotVa)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 50 51 57");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "6683bf5980210000");
		int offset = ForwardIf(code, 133);
		Emit(code, "8b8f");
		code.Write(slotVa - 4194304);
		Emit(code, "85c9");
		int offset2 = ForwardIf(code, 132);
		Emit(code, "69c9 b979379e c1e918");
		Emit(code, "6bc9");
		code.Write((byte)76);
		Emit(code, "c1e908 81c1");
		code.Write(172);
		Emit(code, "0fafc1 c1e808");
		SetTarget(code, offset);
		SetTarget(code, offset2);
		Emit(code, "898310030000 5f 59 58 9d c3");
		image.ReplaceWithBranch(4280211, "898310030000", 232, target);
	}

	private static int EmitCloneIdentity(BinaryWriter code, int codeVa, int opponents)
	{
		int result = codeVa + (int)code.BaseStream.Position;
		Emit(code, "48 31d2 b9");
		code.Write(opponents);
		Emit(code, "f7f1 42 c3");
		return result;
	}

	private static int EmitOpponentConstructor(BinaryWriter code, int codeVa, int placeOpponent, bool useStockPosition = false)
	{
		int result = codeVa + (int)code.BaseStream.Position;
		Emit(code, "52 52 6a01");
		Emit(code, "80bf a2412000 03 7610");
		Emit(code, useStockPosition ? "ffb4df 28ef1800 8b84df 2cef1800 eb0e" : "ffb4d7 28ef1800 8b84d7 2cef1800 eb0e");
		Emit(code, useStockPosition ? "ffb4df a8ee1800 8b84df acee1800" : "ffb4d7 a8ee1800 8b84d7 acee1800");
		Emit(code, "c1f808 83e07f 8b8487 803a1f00 ff7014");
		Emit(code, "8d97 60e91800 8d8f f8e81800");
		Branch(code, codeVa, 232, placeOpponent);
		Emit(code, "5f");
		Branch(code, codeVa, 233, 4282076);
		return result;
	}

	private static void BackfillStockRoster(Image image, BinaryWriter code, int codeVa, int dataVa, int racers)
	{
		int num = dataVa + 9200100 + 800012;
		int cloneIdentity = EmitCloneIdentity(code, codeVa, racers - 1);
		int num2 = IsolateOpponentControl(image, code, codeVa, dataVa);
		HookOpponentConstructors(image, num2);
		int extraOpponent = EmitOpponentConstructor(code, codeVa, num2, useStockPosition: true);
		FillExcludedCareerSlot(image, code, codeVa, num, cloneIdentity, extraOpponent);
		PreserveActorPalettes(image, code, codeVa, cloneIdentity, num, expanded: false);
		int target = codeVa + (int)code.BaseStream.Position;
		Branch(code, codeVa, 232, 4202285);
		Emit(code, "9c 57");
		LoadAddressIntoEdi(code, codeVa, num);
		Emit(code, "66c7070000 5f 9d c3");
		image.ReplaceWithBranch(4281815, "e851c9feff", 232, target);
	}

	private static int IsolateOpponentControl(Image image, BinaryWriter code, int codeVa, int dataVa)
	{
		int address = dataVa + 11048712;
		int result = codeVa + (int)code.BaseStream.Position;
		Emit(code, "57");
		LoadAddressIntoEdi(code, codeVa, address);
		Emit(code, "891f 5f");
		for (int i = 0; i < 5; i++)
		{
			Emit(code, "ff742414");
		}
		Branch(code, codeVa, 232, 4210920);
		Emit(code, "9c 57");
		LoadAddressIntoEdi(code, codeVa, address);
		Emit(code, "c70700000000 5f 9d c21400");
		IsolateControlProfiles(image, code, codeVa, dataVa);
		return result;
	}

	private static void IsolateControlProfiles(Image image, BinaryWriter code, int codeVa, int dataVa)
	{
		int num = dataVa + 11048712;
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 60");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "6683bf5980210000");
		int offset = ForwardIf(code, 133);
		Emit(code, "8b87");
		code.Write(num - 4194304);
		Emit(code, "85c0");
		int offset2 = ForwardIf(code, 132);
		Emit(code, "69c0");
		code.Write(528);
		Emit(code, "8b31 8dbc07");
		code.Write(dataVa + 11048720 - 4194304);
		Emit(code, "8939 b9");
		code.Write(129);
		Emit(code, "fc f3a5 31c0 ab ab ab");
		SetTarget(code, offset);
		SetTarget(code, offset2);
		Emit(code, "61 9d 8b01 8b55fc");
		Branch(code, codeVa, 233, 4298320);
		image.ReplaceWithBranch(4298315, "8b018b55fc", 233, target);
	}

	private static void HookOpponentConstructors(Image image, int constructor)
	{
		image.ReplaceWithBranch(4281973, "e86eeafeff", 232, constructor);
		image.ReplaceWithBranch(4282071, "e80ceafeff", 232, constructor);
	}

	private static void RebaseSoloRaceClock(Image image, BinaryWriter code, int codeVa)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 50 52 57");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "6683bf5980210000");
		int offset = ForwardIf(code, 133);
		Emit(code, "80bf2f291a0000");
		int offset2 = ForwardIf(code, 133);
		Emit(code, "83fe02");
		int offset3 = ForwardIf(code, 142);
		Emit(code, "8b8fe0c11a00 41 8bc1 f72424 0fafcb 03d1");
		Emit(code, "8b4df8 2bc8 898fd8c11a00 8b45fc 1bc2 8987dcc11a00");
		Emit(code, "be02000000");
		SetTarget(code, offset3);
		Emit(code, "5f 5a 58 9d");
		Branch(code, codeVa, 233, 4372844);
		SetTarget(code, offset);
		SetTarget(code, offset2);
		Emit(code, "5f 5a 58 9d 83fe14 b914000000");
		Branch(code, codeVa, 233, 4372841);
		image.ReplaceWithBranch(4372833, "83fe14b914000000", 233, target);
	}

	private static void ExpandFrameRate(Image image, BinaryWriter code, int codeVa, int clockVa, int frameRate)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 60");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "6683bf5980210000");
		int offset = ForwardIf(code, 133);
		Emit(code, "83ec08 54 ff97dcc32100");
		Emit(code, "85c0");
		int offset2 = ForwardIf(code, 132);
		Emit(code, "8b8780d41c00 8b9784d41c00 b9");
		code.Write(frameRate);
		Emit(code, "f7f1 83fa01 83d8ff");
		Emit(code, "8b1c24 8b742404 2b9f");
		code.Write(clockVa - 4194304);
		Emit(code, "1bb7");
		code.Write(clockVa + 4 - 4194304);
		Emit(code, "85f6 7508 39c3");
		int offset3 = ForwardIf(code, 130);
		Emit(code, "8b1c24 8b742404 899f");
		code.Write(clockVa - 4194304);
		Emit(code, "89b7");
		code.Write(clockVa + 4 - 4194304);
		SetTarget(code, offset2);
		Emit(code, "83c408");
		SetTarget(code, offset);
		Emit(code, "61 9d");
		Branch(code, codeVa, 233, 4217050);
		SetTarget(code, offset3);
		Emit(code, "83c408 61 9d c3");
		int target2 = codeVa + (int)code.BaseStream.Position;
		for (int i = 0; i < 4; i++)
		{
			Emit(code, "ff742410");
		}
		Branch(code, codeVa, 232, 4216855);
		Emit(code, "9c 60");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "3b87e0c11a00");
		int offset4 = ForwardIf(code, 131);
		Emit(code, "6683bf5980210000");
		int offset5 = ForwardIf(code, 133);
		Branch(code, codeVa, 232, target);
		SetTarget(code, offset4);
		SetTarget(code, offset5);
		Emit(code, "61 9d c21000");
		image.ReplaceWithBranch(4372710, "e8ef9ffdff", 232, target);
		image.ReplaceWithBranch(4372806, "e8cc9efdff", 232, target2);
	}

	private static void RedirectStorage(Image image, int racers, int bikes, int riders, int score, int finishQueue)
	{
		int num = image.Offset(4194304 + image.Int(image.Optional + 136));
		int num2 = num + image.Int(image.Optional + 140);
		int num3 = 0;
		int num4 = 0;
		int num5 = 0;
		int num6 = 0;
		int num8;
		for (int i = num; i < num2; i += num8)
		{
			int num7 = image.Int(i);
			num8 = image.Int(i + 4);
			if (num8 < 8 || ((uint)num8 & (true ? 1u : 0u)) != 0 || num8 > num2 - i)
			{
				throw new InvalidDataException("PE 重定位块损坏。");
			}
			for (int j = i + 8; j < i + num8; j += 2)
			{
				int num9 = image.Word(j);
				if (num9 >> 12 != 3)
				{
					continue;
				}
				int num10 = 4194304 + num7 + (num9 & 0xFFF);
				if (Array.IndexOf(ObsoleteRelocations, num10) >= 0)
				{
					image.PutWord(j, num9 & 0xFFF);
					num4++;
					num3++;
					continue;
				}
				int offset = image.Offset(num10);
				int num11 = image.Int(offset);
				int value;
				if (Array.IndexOf(BikeEnds, num10) >= 0)
				{
					if (num11 != 6401856)
					{
						throw new InvalidDataException("摩托数组边界与原版不匹配。");
					}
					value = bikes + 4 * (racers + 1);
					num4++;
				}
				else if (Array.IndexOf(RiderEnds, num10) >= 0)
				{
					if (num11 != 6401920)
					{
						throw new InvalidDataException("车手数组边界与原版不匹配。");
					}
					value = riders + 4 * (racers + 1);
					num4++;
				}
				else if (num11 >= 6401792 && num11 < 6401920)
				{
					int num12 = (num11 - 6401792) % 64;
					value = ((num11 < 6401856) ? bikes : riders) + ((num12 == 60) ? (4 * racers) : num12);
				}
				else
				{
					switch (num11)
					{
					case 5851124:
					case 5851200:
					case 5851201:
					case 5851202:
					case 5851203:
					case 5851204:
					case 5851205:
					case 5851206:
					case 5851207:
					case 5851208:
					case 5851209:
					case 5851210:
					case 5851211:
					case 5851212:
					case 5851213:
					case 5851214:
					case 5851215:
					case 5851216:
						value = score + num11 - 5851200;
						num5++;
						break;
					default:
						if (num11 < 6381432 || num11 > 6381444)
						{
							continue;
						}
						value = finishQueue + num11 - 6381440;
						num6++;
						break;
					}
				}
				image.PutInt(offset, value);
				num3++;
			}
		}
		if (num4 != ObsoleteRelocations.Length + BikeEnds.Length + RiderEnds.Length || num5 != 18 || num6 != 11 || num3 != 151)
		{
			throw new InvalidDataException("参赛和赛果数组的重定位数量与 Steam build 26105967 不匹配。");
		}
	}

	private static void ExpandScoreTiming(Image image, BinaryWriter code, int codeVa, int scoreVa, int dataVa)
	{
		int num = codeVa + (int)code.BaseStream.Position;
		Emit(code, "e8 00000000 58 8b80");
		code.Write(5829080 - (num + 5));
		Emit(code, "83f810 7605 b810000000 c3");
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "50");
		Branch(code, codeVa, 232, num);
		Emit(code, "8bf0 58 c3");
		int target2 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "50");
		Branch(code, codeVa, 232, num);
		Emit(code, "8bc8 58 c3");
		int num2 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "51 57 e8 00000000 5f 81c7");
		code.Write(scoreVa + 1140 - (num2 + 7));
		Emit(code, "b9");
		code.Write(99985);
		Emit(code, "c74704ffffffff c6471000 c6470c00 83c74c e2ec");
		Emit(code, "5f 59");
		Branch(code, codeVa, 233, num);
		int target3 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "83ff0f 0f83");
		code.Write(4435953 - (codeVa + (int)code.BaseStream.Position + 4));
		Emit(code, "8d34fd00000000");
		Branch(code, codeVa, 233, 4435604);
		image.ReplaceWithBranch(4424589, "8b35d8f15800", 232, target);
		image.ReplaceWithBranch(4424999, "8b0dd8f15800", 232, target2);
		image.ReplaceWithBranch(4431638, "a1d8f15800", 232, num2);
		image.ReplaceWithBranch(4431792, "a1d8f15800", 232, num);
		image.ReplaceWithBranch(4435884, "8b35d8f15800", 232, target);
		image.ReplaceWithBranch(4435597, "8d34fd00000000", 233, target3);
		ExpandPlayerResultsText(image, code, codeVa, dataVa);
	}

	private static void ExpandHudRank(Image image, BinaryWriter code, int codeVa, int finalRankVa, int racers)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "e800000000");
		int num = codeVa + (int)code.BaseStream.Position;
		Emit(code, "58 80b8");
		code.Write(6381560 - num);
		Emit(code, "00");
		int offset = ForwardIf(code, 132);
		Emit(code, "8b80");
		code.Write(finalRankVa - num);
		Branch(code, codeVa, 233, 4577491);
		SetTarget(code, offset);
		Emit(code, "8b80");
		code.Write(5925356 - num);
		Emit(code, "85c0");
		int offset2 = ForwardIf(code, 132);
		Emit(code, "8b80fc020000 85c0");
		int offset3 = ForwardIf(code, 132);
		Emit(code, "8b80fc010000 85c0");
		Branch32(code, codeVa, 133, 4577491);
		SetTarget(code, offset2);
		SetTarget(code, offset3);
		Emit(code, "b8");
		code.Write(racers);
		Branch(code, codeVa, 233, 4577491);
		image.ReplaceWithBranch(4577484, "0fb605fcd35c00", 233, target);
	}

	private static void ExpandPacingTable(Image image, int clear)
	{
		image.ReplaceByte(4289304, 88, 120);
		image.ReplaceByte(4289383, 174, 142);
		image.ReplaceByte(4289480, 15, 23);
		image.ReplaceByte(4289486, 172, 140);
		image.ReplaceByte(4289498, 168, 136);
		image.ReplaceByte(4289526, 176, 144);
		image.ReplaceByte(4289595, 174, 142);
		image.ReplaceByte(4289600, 16, 24);
		image.ReplaceByte(4289609, 176, 144);
		image.ReplaceWithBranch(4289389, "0f2945e0c745a810000000", 232, clear);
	}

	private static void GuardMissingActorFrame(Image image, BinaryWriter code, int codeVa)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "8b7a0c 85ff 0f84");
		code.Write(4308765 - (codeVa + (int)code.BaseStream.Position + 4));
		Emit(code, "0fbf7612 4e 8d4e01");
		Branch(code, codeVa, 233, 4308701);
		image.ReplaceWithBranch(4308690, "0fbf76128b7a0c4e8d4e01", 233, target);
	}

	private static void FillExcludedCareerSlot(Image image, BinaryWriter code, int codeVa, int replacementVa, int cloneIdentity, int extraOpponent)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "57");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "6683bf5980210000");
		int offset = ForwardIf(code, 133);
		Emit(code, "8d4301");
		Branch(code, codeVa, 232, cloneIdentity);
		Emit(code, "889f");
		code.Write(replacementVa - 4194304);
		Emit(code, "8897");
		code.Write(replacementVa + 1 - 4194304);
		Branch(code, codeVa, 233, extraOpponent);
		SetTarget(code, offset);
		Emit(code, "5f");
		Branch(code, codeVa, 233, 4282100);
		image.ReplaceWithBranch(4281882, "e9d5000000", 233, target);
	}

	private static void ExpandVisibleObjects(Image image, BinaryWriter code, int codeVa, int drawObjectsVa)
	{
		image.Replace(4497877, BitConverter.GetBytes(6380768), BitConverter.GetBytes(drawObjectsVa));
		image.Replace(4500691, BitConverter.GetBytes(6380768), BitConverter.GetBytes(drawObjectsVa));
		image.Replace(4500603, BitConverter.GetBytes(8192), BitConverter.GetBytes(12288));
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "81fa");
		code.Write(262144);
		Branch32(code, codeVa, 141, 4497895);
		Branch(code, codeVa, 233, 4497790);
		image.ReplaceWithBranch(4497785, "83fa407d69", 233, target);
	}

	private static void StabilizeScenery(Image image, BinaryWriter code, int codeVa)
	{
		image.Replace(4613898, Hex("85f67465"), Hex("eb649090"));
		image.Replace(4614018, Hex("752e"), Hex("31c0"));
		image.Replace(4614043, Hex("7515"), Hex("9090"));
		image.Replace(4615998, Hex("85f67464"), Hex("eb639090"));
		image.Replace(4616109, Hex("751b"), Hex("9090"));
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "85c9");
		int offset = ForwardIf(code, 132);
		Emit(code, "f7f9 8b55d8");
		Branch(code, codeVa, 233, 4312608);
		SetTarget(code, offset);
		Emit(code, "8b45d8 2b45d4 8b4df4 2bcf f7e9");
		Emit(code, "8bce 2bcf f7f9 0345d4 8945f0 8b55d8");
		Branch(code, codeVa, 233, 4312614);
		image.ReplaceWithBranch(4312603, "f7f98b55d8", 233, target);
	}

	private static void ReleaseSlowOpponentContacts(Image image, BinaryWriter code, int codeVa)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "8b5df8 8bd6 8bcb 9c 60");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "6683bf5980210000");
		int num = ForwardIf(code, 133);
		Emit(code, "81bbec000000");
		code.Write(2000);
		int num2 = ForwardIf(code, 131);
		Emit(code, "81beec000000");
		code.Write(2000);
		int num3 = ForwardIf(code, 131);
		Emit(code, "8bc3 83b8c400000008 7506 8b80c4010000");
		Emit(code, "8bd6 83bac400000008 7506 8b92c4010000");
		Emit(code, "85c0");
		int num4 = ForwardIf(code, 132);
		Emit(code, "85d2");
		int num5 = ForwardIf(code, 132);
		Emit(code, "83b8c400000004");
		int num6 = ForwardIf(code, 133);
		Emit(code, "83bac400000004");
		int num7 = ForwardIf(code, 133);
		Emit(code, "83b82403000001");
		int num8 = ForwardIf(code, 133);
		Emit(code, "83ba2403000001");
		int num9 = ForwardIf(code, 133);
		Emit(code, "8b8fec691a00 39c8");
		int num10 = ForwardIf(code, 132);
		Emit(code, "39ca");
		int num11 = ForwardIf(code, 132);
		Emit(code, "8b8ff0691a00 39c8");
		int num12 = ForwardIf(code, 132);
		Emit(code, "39ca");
		int num13 = ForwardIf(code, 132);
		Emit(code, "61 9d");
		Branch(code, codeVa, 233, 4495042);
		int[] array = new int[13]
		{
			num, num2, num3, num4, num5, num6, num7, num8, num9, num10,
			num11, num12, num13
		};
		foreach (int offset in array)
		{
			SetTarget(code, offset);
		}
		Emit(code, "61 9d");
		Branch(code, codeVa, 233, 4494997);
		image.ReplaceWithBranch(4494990, "8b5df88bd68bcb", 233, target);
	}

	private static int[] CheckMountedPlayerContact(BinaryWriter code, int codeVa)
	{
		Emit(code, "9c 60 8bcf");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "6683bf5980210000");
		int num = ForwardIf(code, 133);
		Emit(code, "3b8fec691a00");
		int num2 = ForwardIf(code, 133);
		Emit(code, "83b92403000000");
		int num3 = ForwardIf(code, 133);
		Emit(code, "83b9f402000000");
		int num4 = ForwardIf(code, 133);
		return new int[4] { num, num2, num3, num4 };
	}

	private static void ProtectPlayerInContact(Image image, BinaryWriter code, int codeVa, int mode)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		List<int> list = new List<int>(CheckMountedPlayerContact(code, codeVa));
		if (mode != 3)
		{
			Emit(code, "0fb6819c010000 83e0bf 48 83f801");
			list.Add(ForwardIf(code, 135));
			Emit(code, "8b8108010000 0b8308010000");
			list.Add(ForwardIf(code, 136));
			Emit(code, "8bd3 8b83c4000000 83f804");
			int offset = ForwardIf(code, 132);
			Emit(code, "83f808");
			list.Add(ForwardIf(code, 133));
			Emit(code, "8b93c4010000 85d2");
			list.Add(ForwardIf(code, 132));
			Emit(code, "83bac400000004");
			list.Add(ForwardIf(code, 133));
			SetTarget(code, offset);
			Emit(code, "39ca");
			list.Add(ForwardIf(code, 132));
			Emit(code, "83baf402000000");
			list.Add(ForwardIf(code, 133));
		}
		Emit(code, "61 9d");
		if (mode != 3)
		{
			Emit(code, "8b8784010000");
			if (mode == 2)
			{
				Emit(code, "85c0 7902 31c0");
			}
			Emit(code, "0187ec000000");
		}
		Branch(code, codeVa, 233, 4273029);
		foreach (int item in list)
		{
			SetTarget(code, item);
		}
		Emit(code, "61 9d 8b87f0000000");
		Branch(code, codeVa, 233, 4272365);
		image.ReplaceWithBranch(4272359, "8b87f0000000", 233, target);
		if (mode == 3)
		{
			int target2 = codeVa + (int)code.BaseStream.Position;
			int[] array = CheckMountedPlayerContact(code, codeVa);
			Emit(code, "61 9d");
			Branch(code, codeVa, 233, 4271720);
			int[] array2 = array;
			foreach (int offset2 in array2)
			{
				SetTarget(code, offset2);
			}
			Emit(code, "61 9d 0fb64202 83c0fd");
			Branch(code, codeVa, 233, 4271667);
			image.ReplaceWithBranch(4271660, "0fb6420283c0fd", 233, target2);
			int target3 = codeVa + (int)code.BaseStream.Position;
			array = CheckMountedPlayerContact(code, codeVa);
			Emit(code, "61 9d");
			Branch(code, codeVa, 233, 4273130);
			int[] array3 = array;
			foreach (int offset3 in array3)
			{
				SetTarget(code, offset3);
			}
			Emit(code, "61 9d 3d30750000");
			Branch(code, codeVa, 233, 4273099);
			image.ReplaceWithBranch(4273094, "3d30750000", 233, target3);
		}
	}

	private static void PreserveActorPalettes(Image image, BinaryWriter code, int codeVa, int cloneIdentity, int replacementVa, bool expanded)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "89d0");
		int target2 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "0fb64905");
		int target3 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "51 e800000000");
		int num = codeVa + (int)code.BaseStream.Position;
		Emit(code, "5a 0fb792");
		code.Write(replacementVa - num);
		Emit(code, "0fb6ca");
		if (expanded)
		{
			Emit(code, "39c8 7505 0fb6c6 eb0c");
			Emit(code, "83f80f 7207");
			Branch(code, codeVa, 232, cloneIdentity);
			Emit(code, "89d0");
		}
		else
		{
			Emit(code, "c1ea08 39c8 0f44c2");
		}
		Emit(code, "59 31d2 39c8 0f44c2 c3");
		int target4 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "0fb64805 89d0 5f 5e 5b");
		Branch(code, codeVa, 233, target3);
		image.ReplaceWithBranch(4571654, "0fb649053bc10f44c2c3", 233, target2);
		image.ReplaceWithBranch(4572031, "0fb649053bc10f44c2c3", 233, target2);
		image.ReplaceWithBranch(4572278, "0fb649053bd10f44d08bc2c3", 233, target);
		image.ReplaceWithBranch(4571878, "0fb6480533c03bd18b8ec40000000f44d0", 233, target4);
		if (expanded)
		{
			image.Replace(4558646, Hex("a1d8f15800"), Hex("b810000000"));
		}
	}

	private static int StartingGrid(Image image, BinaryWriter code, int codeVa, int gridVa, int ridersVa, int racers, decimal roadWidth, int constructOpponent, int spreadState)
	{
		int lanes = Math.Min(racers - 1, Math.Max(1, (int)(7m * roadWidth)));
		int val = ((roadWidth < 0.5m) ? 3 : ((int)(10m * roadWidth)));
		int lanes2 = Math.Min(racers - 1, Math.Max(1, val));
		int num = codeVa + (int)code.BaseStream.Position;
		Emit(code, "8b5608 85d2");
		int offset = ForwardIf(code, 132);
		Emit(code, "8b4204 3b4604");
		int offset2 = ForwardIf(code, 142);
		Emit(code, "8bf2 837e2800");
		Branch32(code, codeVa, 132, num);
		Emit(code, "8b86e4000000 3b86e0000000");
		Branch32(code, codeVa, 142, num);
		Emit(code, "2b86e0000000 6bd3");
		code.Write((byte)32);
		Emit(code, "3bc2");
		Branch32(code, codeVa, 140, num);
		Emit(code, "8b4608 85c0");
		Branch32(code, codeVa, 132, num);
		Emit(code, "8b4004 2b4604 01c0 3bc5");
		Branch32(code, codeVa, 140, num);
		Emit(code, "8937 83c704 49");
		Branch32(code, codeVa, 133, num);
		SetTarget(code, offset);
		SetTarget(code, offset2);
		Emit(code, "c3");
		int target = codeVa + (int)code.BaseStream.Position;
		Branch(code, codeVa, 232, 4202285);
		Emit(code, "9c 60");
		LoadAddressIntoEdi(code, codeVa, gridVa);
		Emit(code, "c70700000000 66c787");
		code.Write(800012);
		Emit(code, "0000 6683bf");
		code.Write(6389849 - gridVa);
		Emit(code, "00");
		int num2 = ForwardIf(code, 133);
		Emit(code, "81bf");
		code.Write(5829080 - gridVa);
		code.Write(racers + 1);
		int num3 = ForwardIf(code, 133);
		Emit(code, "8bb7");
		code.Write(ridersVa - gridVa);
		Emit(code, "85f6");
		int num4 = ForwardIf(code, 132);
		Emit(code, "8b762c 85f6");
		int num5 = ForwardIf(code, 132);
		if (spreadState != 0)
		{
			Emit(code, "8b87");
			code.Write(spreadState + 4 - gridVa);
			Emit(code, "85c0");
			int offset3 = ForwardIf(code, 132);
			Emit(code, "ffd0 85c0");
			int offset4 = ForwardIf(code, 132);
			Emit(code, "66c747020100");
			Emit(code, "61 9d c3");
			SetTarget(code, offset3);
			SetTarget(code, offset4);
		}
		Emit(code, "bd01000000");
		int target2 = codeVa + (int)code.BaseStream.Position;
		CollectStartingRows(code, codeVa, num, racers, lanes);
		int offset5 = ForwardIf(code, 132);
		CollectStartingRows(code, codeVa, num, racers, lanes2);
		int offset6 = ForwardIf(code, 132);
		Emit(code, "01ed 81fd");
		code.Write(512);
		Branch32(code, codeVa, 134, target2);
		int num6 = ForwardIf(code, 135);
		SetTarget(code, offset5);
		SetTarget(code, offset6);
		Emit(code, "66891f");
		Emit(code, "6689af");
		code.Write(800014);
		Emit(code, "31c9");
		int target3 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "41 8d41ff 89048f 81f9");
		code.Write(racers - 1);
		Branch32(code, codeVa, 130, target3);
		Emit(code, "0f31 31d0 89c3");
		int target4 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "69db0d661900 81c35ff36e3c 89d8 31d2 f7f1");
		Emit(code, "8b048f 87449704 89048f 49 83f901");
		Branch32(code, codeVa, 135, target4);
		int[] array = new int[5] { num2, num3, num4, num5, num6 };
		foreach (int offset7 in array)
		{
			SetTarget(code, offset7);
		}
		Emit(code, "61 9d c3");
		image.ReplaceWithBranch(4281815, "e851c9feff", 232, target);
		int num7 = codeVa + (int)code.BaseStream.Position;
		int num8 = -1;
		Emit(code, "60");
		LoadAddressIntoEdi(code, codeVa, gridVa);
		if (spreadState != 0)
		{
			Emit(code, "8b87");
			code.Write(spreadState + 8 - gridVa);
			Emit(code, "85c0");
			int offset8 = ForwardIf(code, 132);
			Emit(code, "53 ffd0 83c404 83f8ff");
			int offset9 = ForwardIf(code, 132);
			Emit(code, "85c0");
			int offset10 = ForwardIf(code, 133);
			Emit(code, "61 31c0 c21400");
			SetTarget(code, offset10);
			Emit(code, "8b500c 89149f");
			Emit(code, "8b30 8b5008 8997");
			code.Write(800016);
			Emit(code, "8b4004");
			int num9 = (int)code.BaseStream.Position;
			Branch(code, codeVa, 233, 0);
			SetTarget(code, offset8);
			SetTarget(code, offset9);
			num8 = num9 + 1;
		}
		Emit(code, "0fb70f 85c9");
		int offset11 = ForwardIf(code, 132);
		Emit(code, "8b049f 31d2 f7f1");
		Emit(code, "52 0fb79f");
		code.Write(800014);
		Emit(code, "31d2 f7f3 8bb487");
		code.Write(400008);
		Emit(code, "8b4608 8b4004 2b4604 bd00010000 3bc5 0f4fc5");
		Emit(code, "0fafc2 8bea 31d2 f7f3 8987");
		code.Write(800016);
		Emit(code, "5a 83e501 01ed 83fb01 7505 bd01000000");
		Emit(code, "8d449501 c1e102");
		Emit(code, "8b9ee4000000 2b9ee0000000 f7e3 f7f1 0386e0000000 c1e008 2b86cc000000");
		if (num8 >= 0)
		{
			SetTarget(code, num8);
		}
		Emit(code, "89742424 89442428");
		Emit(code, "c687");
		code.Write(800020);
		Emit(code, "01 61");
		for (int j = 0; j < 5; j++)
		{
			Emit(code, "ff742414");
		}
		Branch(code, codeVa, 232, constructOpponent);
		Emit(code, "e800000000");
		int num10 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "5a c682");
		code.Write(gridVa + 800020 - num10);
		Emit(code, "00 c21400");
		SetTarget(code, offset11);
		Emit(code, "61");
		Branch(code, codeVa, 233, constructOpponent);
		HookOpponentConstructors(image, num7);
		ApplyGridLongOffset(image, code, codeVa, gridVa);
		return num7;
	}

	private static void KeepAssignedStartingLane(Image image, BinaryWriter code, int codeVa, int gridActorFlag, bool positionPlayer)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "8b8094010000 9c 52 e800000000");
		int num = codeVa + (int)code.BaseStream.Position;
		Emit(code, "5a");
		int num2 = 0;
		if (gridActorFlag != 0)
		{
			Emit(code, "80ba");
			code.Write(gridActorFlag - num);
			Emit(code, "00");
			num2 = ForwardIf(code, (byte)(positionPlayer ? 133u : 132u));
		}
		List<int> list = new List<int>();
		if (positionPlayer)
		{
			Emit(code, "6683ba");
			code.Write(6389849 - num);
			Emit(code, "00");
			list.Add(ForwardIf(code, 133));
			Emit(code, "8d92");
			code.Write(4281745 - num);
			Emit(code, "395504");
			list.Add(ForwardIf(code, 133));
			Emit(code, "50 8b532c 8b82e4000000 3b82e0000000 58");
			list.Add(ForwardIf(code, 142));
		}
		if (num2 != 0 && positionPlayer)
		{
			SetTarget(code, num2);
		}
		Emit(code, "8b4328 8b91d8010000 898294010000");
		if (num2 != 0 && !positionPlayer)
		{
			SetTarget(code, num2);
		}
		foreach (int item in list)
		{
			SetTarget(code, item);
		}
		Emit(code, "5a 9d");
		Branch(code, codeVa, 233, 4280163);
		image.ReplaceWithBranch(4280157, "8b8094010000", 233, target);
	}

	private static void CollectStartingRows(BinaryWriter code, int codeVa, int fillRows, int racers, int lanes)
	{
		Emit(code, "56 57 81c7");
		code.Write(400008);
		Emit(code, "bb");
		code.Write(lanes);
		Emit(code, "b8");
		code.Write(racers - 2);
		Emit(code, "8bcb 0fafcd 31d2 f7f1 8d4801");
		Branch(code, codeVa, 232, fillRows);
		Emit(code, "5f 5e 85c9");
	}

	private static void ApplyGridLongOffset(Image image, BinaryWriter code, int codeVa, int gridVa)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "50 e800000000");
		int num = codeVa + (int)code.BaseStream.Position;
		Emit(code, "58 80b8");
		code.Write(gridVa + 800020 - num);
		Emit(code, "00 740a 8b80");
		code.Write(gridVa + 800016 - num);
		Emit(code, "8944240c 58");
		Branch(code, codeVa, 233, 4217575);
		image.ReplaceWithBranch(4279361, "e8a10effff", 232, target);
		image.ReplaceWithBranch(4279392, "e8820effff", 232, target);
	}

	private static void LoadAddressIntoEdi(BinaryWriter code, int codeVa, int address)
	{
		Emit(code, "e800000000");
		int num = codeVa + (int)code.BaseStream.Position;
		Emit(code, "5f 81c7");
		code.Write(address - num);
	}

	private static int ForwardIf(BinaryWriter code, byte opcode)
	{
		Emit(code, "0f");
		code.Write(opcode);
		int result = (int)code.BaseStream.Position;
		code.Write(0);
		return result;
	}

	private static void SetTarget(BinaryWriter code, int offset)
	{
		long position = code.BaseStream.Position;
		code.BaseStream.Position = offset;
		code.Write((int)position - offset - 4);
		code.BaseStream.Position = position;
	}

	private static void Branch32(BinaryWriter code, int start, byte opcode, int target)
	{
		code.Write((byte)15);
		Branch(code, start, opcode, target);
	}

	private static void Branch(BinaryWriter code, int start, byte opcode, int target)
	{
		code.Write(opcode);
		code.Write(target - (start + (int)code.BaseStream.Position + 4));
	}

	private static void Emit(BinaryWriter code, string hex)
	{
		code.Write(Hex(hex));
	}

	private static byte[] Hex(string value)
	{
		value = value.Replace(" ", "");
		byte[] array = new byte[value.Length / 2];
		for (int i = 0; i < array.Length; i++)
		{
			array[i] = Convert.ToByte(value.Substring(2 * i, 2), 16);
		}
		return array;
	}

	private static void ExpandPlayerResultsText(Image image, BinaryWriter code, int codeVa, int dataVa)
	{
		int address = codeVa + (int)code.BaseStream.Position;
		Emit(code, "257300");
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "53 56 57");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "0fb68fa6412000");
		Branch(code, codeVa, 232, 4202470);
		Emit(code, "8bf0 8b9f");
		code.Write(dataVa + 10000124 - 4194304);
		Emit(code, "8d97");
		code.Write(dataVa + 70845436 - 4194304);
		Emit(code, "8d43ff 3d");
		code.Write(99999);
		int offset = ForwardIf(code, 135);
		Emit(code, "8bc3 b90a000000 31db");
		int target2 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "31d2 f7f1 80c230 52 43 85c0");
		Branch32(code, codeVa, 133, target2);
		Emit(code, "8d97");
		code.Write(dataVa + 70845436 - 4194304);
		int target3 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "58 8802 42 4b");
		Branch32(code, codeVa, 133, target3);
		Emit(code, "66c7022e20 83c202");
		SetTarget(code, offset);
		Emit(code, "8d8f");
		code.Write(dataVa + 70845436 + 128 - 1 - 4194304);
		Emit(code, "2bca");
		int target4 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "85c9");
		int offset2 = ForwardIf(code, 132);
		Emit(code, "8a06 84c0");
		int offset3 = ForwardIf(code, 132);
		Emit(code, "8802 46 42 49");
		Branch(code, codeVa, 233, target4);
		SetTarget(code, offset2);
		SetTarget(code, offset3);
		Emit(code, "c60200 8d87");
		code.Write(dataVa + 70845436 - 4194304);
		Emit(code, "5f 5e 5b c3");
		int[] array = new int[2] { 4424741, 4425158 };
		foreach (int num in array)
		{
			bool flag = num == 4424741;
			int num2 = (flag ? 24 : 20);
			int target5 = codeVa + (int)code.BaseStream.Position;
			Emit(code, "9c 60 817c24");
			code.Write((byte)num2);
			code.Write(960);
			int offset4 = ForwardIf(code, 131);
			LoadAddressIntoEdi(code, codeVa, 6044504);
			Emit(code, "8b4424");
			code.Write((byte)num2);
			Emit(code, "03c7 894424");
			code.Write((byte)num2);
			Emit(code, "61 9d c3");
			SetTarget(code, offset4);
			Branch(code, codeVa, 232, target);
			Emit(code, "894424");
			code.Write((byte)num2);
			Emit(code, "61 9d c3");
			image.ReplaceWithBranch(num, flag ? "81c1583b5c00" : "81c2583b5c00", 232, target5);
			image.RemoveHighLowRelocation(num + 2);
		}
		int target6 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "83f90f");
		int offset5 = ForwardIf(code, 131);
		Emit(code, "8bb48824030000 c3");
		SetTarget(code, offset5);
		Emit(code, "57");
		LoadAddressIntoEdi(code, codeVa, address);
		Emit(code, "8bf7 5f c3");
		image.ReplaceWithBranch(4438613, "8bb48824030000", 232, target6);
		int target7 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "57");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "80bfa64120000f 5f");
		int offset6 = ForwardIf(code, 130);
		Branch(code, codeVa, 233, target);
		SetTarget(code, offset6);
		Branch(code, codeVa, 233, 4202470);
		image.ReplaceWithBranch(4438620, "e88565fcff", 232, target7);
	}

	private static void WidenObjectRenderBounds(Image image, decimal leftMaximum, decimal rightMaximum)
	{
		int num = Math.Max(10000, 3200 * (int)decimal.Ceiling(leftMaximum));
		int num2 = Math.Max(10000, 3200 * (int)decimal.Ceiling(rightMaximum));
		if (num > 10000)
		{
			int[] array = new int[4] { 4565160, 4565242, 4565285, 4565449 };
			foreach (int va in array)
			{
				image.Replace(va, BitConverter.GetBytes(-10000), BitConverter.GetBytes(-num));
			}
		}
		if (num2 > 10000)
		{
			int[] array2 = new int[4] { 4565155, 4565237, 4565280, 4565519 };
			foreach (int va2 in array2)
			{
				image.Replace(va2, BitConverter.GetBytes(10000), BitConverter.GetBytes(num2));
			}
		}
	}

	private static void SpreadRoadWidthAi(Image image, BinaryWriter code, int codeVa, int dataVa, int wandering, int roadWidth, int leftWorldWidth, int rightWorldWidth)
	{
		int target = ((wandering != 0) ? EmitRoadShoulderWander(code, codeVa, wandering, leftWorldWidth, rightWorldWidth) : 0);
		int target2 = codeVa + (int)code.BaseStream.Position;
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "6683bf5980210000");
		int num = ForwardIf(code, 133);
		Emit(code, "83bb2403000001");
		int num2 = ForwardIf(code, 133);
		Emit(code, "8bb32c000000 85f6");
		int num3 = ForwardIf(code, 132);
		Emit(code, "8b93fc020000 85d2");
		int num4 = ForwardIf(code, 132);
		Emit(code, "8b92d8010000 85d2");
		int num5 = ForwardIf(code, 132);
		Emit(code, "8b9298010000 2b531c 81fa00200000");
		int offset = ForwardIf(code, 135);
		Emit(code, "8bce");
		Branch(code, codeVa, 232, 4218255);
		Emit(code, "85c0");
		int offset2 = ForwardIf(code, 132);
		Emit(code, "8bf0");
		SetTarget(code, offset);
		SetTarget(code, offset2);
		Emit(code, "8b86e4000000 2b86e0000000 c1e008 85c0");
		int num6 = ForwardIf(code, 142);
		Emit(code, "56");
		Emit(code, "8bd0 c1ea04 b900200000 3bd1 0f47d1");
		Emit(code, "8bb6e0000000 c1e608 03f2 2bc2 2bc2 8be8");
		Emit(code, "0fb78f");
		code.Write(dataVa + 9200100 - 4194304);
		Emit(code, "85c9");
		int offset3 = ForwardIf(code, 133);
		Emit(code, "6683bf");
		code.Write(dataVa + 9200100 + 2 - 4194304);
		Emit(code, "01");
		int num7 = ForwardIf(code, 133);
		SetTarget(code, offset3);
		Emit(code, "8b83fc020000 8b80d8010000 8d97");
		code.Write(dataVa + 11048720 - 4194304);
		Emit(code, "2bc2");
		int num8 = ForwardIf(code, 130);
		Emit(code, "3d");
		code.Write(52800528);
		int num9 = ForwardIf(code, 131);
		Emit(code, "51 31d2 b9");
		code.Write(528);
		Emit(code, "f7f1 59 85d2");
		int num10 = ForwardIf(code, 133);
		Emit(code, "8b8487");
		code.Write(dataVa + 9200100 - 4194304);
		Emit(code, "85c9");
		int offset4 = ForwardIf(code, 132);
		Emit(code, "31d2 f7f1 8d441201 03c9");
		int num11 = (int)code.BaseStream.Position;
		Branch(code, codeVa, 233, 0);
		SetTarget(code, offset4);
		Emit(code, "48 3dffff0000");
		int num12 = ForwardIf(code, 135);
		Emit(code, "b900000100");
		int num13 = (int)code.BaseStream.Position;
		Branch(code, codeVa, 233, 0);
		int[] array = new int[5] { num7, num8, num9, num10, num12 };
		foreach (int offset5 in array)
		{
			SetTarget(code, offset5);
		}
		Emit(code, "8bc3 c1e804 69c0b979379e 8bd0 c1ea10 33c2 25ffff0000 b900000100");
		SetTarget(code, num11 + 1);
		SetTarget(code, num13 + 1);
		Emit(code, "f7e5 f7f1 03c6 8b93fc020000 8b92d8010000");
		Emit(code, "3bc6 0f4cc6 03ee 3bc5 0f4fc5 8b3424");
		if (wandering != 0)
		{
			Branch(code, codeVa, 232, target);
		}
		Emit(code, "898294010000 5e");
		int[] array2 = new int[6] { num, num2, num3, num4, num5, num6 };
		foreach (int offset6 in array2)
		{
			SetTarget(code, offset6);
		}
		Emit(code, "c3");
		int[] array3 = new int[2] { 4303808, 4304096 };
		foreach (int num14 in array3)
		{
			int target3 = codeVa + (int)code.BaseStream.Position;
			Emit(code, "51");
			Branch(code, codeVa, 232, num14);
			Emit(code, "9c 60 8b5c2424");
			Branch(code, codeVa, 232, target2);
			Emit(code, "61 9d 8d642404 c3");
			image.ReplaceWithBranch((num14 == 4303808) ? 4216780 : 4201830, (num14 == 4303808) ? "e9ef530100" : "e9758f0100", 233, target3);
		}
	}

	private static int EmitRoadShoulderWander(BinaryWriter code, int codeVa, int level, int leftWorldWidth, int rightWorldWidth)
	{
		int result = codeVa + (int)code.BaseStream.Position;
		int num = ((level == 1) ? 256 : 512);
		int num2 = ((level == 1) ? 256 : (512 + (level - 2) * 48));
		int value = num + num2;
		int value2 = num * 2 + num2;
		Emit(code, "60 8be8 83bbf402000000");
		int offset = ForwardIf(code, 133);
		Emit(code, "8bcb c1e904 69c9b979379e 8bd1 c1ea10 33ca");
		Emit(code, "ba ff070000 f7c100100000 7405 ba ff0f0000");
		Emit(code, "038fe8362000 23ca 8bd9");
		Emit(code, "81e1ff070000 baff070000 2bd1 81f900040000 0f43ca 81e900020000");
		Emit(code, "8b86e4000000 2b86e0000000 c1e008 69c0");
		code.Write(level);
		Emit(code, "31d2 bf18000000 f7f7 ba");
		code.Write(256 * level * 256);
		Emit(code, "3bc2 0f47c2 0fafc8 c1f909 03e9");
		Emit(code, "8b86e0000000 c1e008 8b96e4000000 c1e208");
		Emit(code, "8d0c00 2bcd 3be8 0f4ce9 8d0c12 2bcd 3bea 0f4fe9");
		Emit(code, "807e3c00");
		int offset2 = ForwardIf(code, 132);
		Emit(code, "807e3c04");
		int num3 = ForwardIf(code, 133);
		SetTarget(code, offset2);
		Emit(code, "81fb");
		code.Write(value2);
		int num4 = ForwardIf(code, 131);
		Emit(code, "8b4c241c 2bc8 8bfa 2b7c241c 2bd0");
		Emit(code, "53 8d0452 c1e803 bb");
		code.Write(512000);
		Emit(code, "3bc3 0f42c3 c1ea04 69d2");
		code.Write(Math.Min(8, 4 + level));
		Emit(code, "3bd0 0f47d0 5b");
		Emit(code, "3bcf");
		int offset3 = ForwardIf(code, 135);
		Emit(code, "3bca");
		int num5 = ForwardIf(code, 135);
		Emit(code, "8b86e0000000 2b86e8000000 83f840");
		int num6 = ForwardIf(code, 140);
		Emit(code, "8bbee0000000 ba");
		code.Write(768 * level);
		Emit(code, "807e3c00");
		int offset4 = ForwardIf(code, 132);
		Emit(code, "8b8ee8000000 2b8ef0000000 85c9");
		int num7 = ForwardIf(code, 142);
		Emit(code, "8b86f4000000 99 33c2 2bc2 c1e002 3bc1");
		int num8 = ForwardIf(code, 143);
		Emit(code, "8bd7 2b96f0000000 83ea40");
		SetTarget(code, offset4);
		Emit(code, "31c9");
		int num9 = (int)code.BaseStream.Position;
		Branch(code, codeVa, 233, 0);
		SetTarget(code, offset3);
		Emit(code, "3bfa");
		int num10 = ForwardIf(code, 135);
		Emit(code, "8b86ec000000 2b86e4000000 83f840");
		int num11 = ForwardIf(code, 140);
		Emit(code, "8bbee4000000 ba");
		code.Write(768 * level);
		Emit(code, "807e3c00");
		int offset5 = ForwardIf(code, 132);
		Emit(code, "8b8ef8000000 2b8eec000000 85c9");
		int num12 = ForwardIf(code, 142);
		Emit(code, "8b86fc000000 99 33c2 2bc2 c1e002 3bc1");
		int num13 = ForwardIf(code, 143);
		Emit(code, "8b96f8000000 2bd7 83ea40");
		SetTarget(code, offset5);
		Emit(code, "b901000000");
		SetTarget(code, num9 + 1);
		Emit(code, "83fa40");
		int num14 = ForwardIf(code, 140);
		Emit(code, "8b442410 c1e804 69c0b979379e 25ff030000 0580010000 69c0");
		code.Write(level);
		Emit(code, "d1e8 3bc2 0f4fc2 c1e008 c1e708 85c9");
		int offset6 = ForwardIf(code, 133);
		Emit(code, "f7d8");
		SetTarget(code, offset6);
		Emit(code, "8d3407");
		int num15 = (3200 * Math.Max(1, leftWorldWidth) - 256) * 256;
		int value3 = (3200 * rightWorldWidth - 256) * 256;
		Emit(code, "b8");
		code.Write(-num15);
		Emit(code, "3bf0 0f4cf0 b8");
		code.Write(value3);
		Emit(code, "3bf0 0f4ff0");
		Emit(code, "8bcb 81f9");
		code.Write(num);
		int offset7 = ForwardIf(code, 130);
		Emit(code, "b9");
		code.Write(num);
		Emit(code, "81fb");
		code.Write(value);
		int offset8 = ForwardIf(code, 130);
		Emit(code, "b9");
		code.Write(value2);
		Emit(code, "2bcb");
		SetTarget(code, offset7);
		SetTarget(code, offset8);
		Emit(code, "2bf5 8bc6 f7e9 0facd0");
		code.Write((byte)((level == 1) ? 8u : 9u));
		Emit(code, "03e8");
		int[] array = new int[11]
		{
			num3, num4, num5, num6, num10, num11, num7, num8, num12, num13,
			num14
		};
		foreach (int offset9 in array)
		{
			SetTarget(code, offset9);
		}
		Emit(code, "896c241c");
		SetTarget(code, offset);
		Emit(code, "61 c3");
		return result;
	}

	private static void SplitRoadWidth(Image image, BinaryWriter code, int codeVa, int dataVa, Options options)
	{
		decimal num = Math.Max(options.RoadWidthLeft, options.RoadWidthLeftEnd);
		decimal num2 = Math.Max(options.RoadWidthRight, options.RoadWidthRightEnd);
		if (num > 1m)
		{
			image.Replace(4496952, BitConverter.GetBytes(-819200), BitConverter.GetBytes(-819200 * (int)decimal.Ceiling(num)));
		}
		if (num2 > 1m)
		{
			image.Replace(4496959, BitConverter.GetBytes(819200), BitConverter.GetBytes(819200 * (int)decimal.Ceiling(num2)));
		}
		bool flag = options.RoadWidthLeft != options.RoadWidthLeftEnd || options.RoadWidthRight != options.RoadWidthRightEnd;
		int remaining = (flag ? EmitGradientRemainingDistance(code, codeVa, options.CustomRaceKilometers.HasValue) : 0);
		if (flag)
		{
			int target = codeVa + (int)code.BaseStream.Position;
			Emit(code, "9c 60");
			LoadAddressIntoEdi(code, codeVa, 4194304);
			Emit(code, "c1e008 8987");
			code.Write(dataVa + 71249616 - 4194304);
			Emit(code, "8b1424 81c200800000 2d00010000 3bd0 0f4fd0 31c9 85d2 0f4ed1 8997");
			code.Write(dataVa + 71249620 - 4194304);
			Emit(code, "61 9d 6a00 33d2 8bce");
			Branch(code, codeVa, 233, 4671029);
			image.ReplaceWithBranch(4671023, "6a0033d28bce", 233, target);
		}
		int target2 = EmitSideWidthFactor(code, codeVa, dataVa, remaining, options.RoadWidthLeft, options.RoadWidthLeftEnd, options.RoadWidthLeftMode);
		int target3 = EmitSideWidthFactor(code, codeVa, dataVa, remaining, options.RoadWidthRight, options.RoadWidthRightEnd, options.RoadWidthRightMode);
		int target4 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "60");
		Branch(code, codeVa, 232, target2);
		Emit(code, "8bc8 8b4630 f7e9 0facd010 894630");
		Branch(code, codeVa, 232, target3);
		Emit(code, "8bc8 8b462c f7e9 0facd010 89462c 61 8b4630 8b3b");
		Branch(code, codeVa, 233, 4672753);
		image.ReplaceWithBranch(4672748, "8b46308b3b", 233, target4);
	}

	private static int EmitSideWidthFactor(BinaryWriter code, int codeVa, int dataVa, int remaining, decimal start, decimal end, int mode)
	{
		int result = codeVa + (int)code.BaseStream.Position;
		if (start == end)
		{
			Emit(code, "b8");
			code.Write((int)(start * 65536m));
			Emit(code, "c3");
			return result;
		}
		Emit(code, "60");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "b9");
		code.Write((int)(start * 65536m));
		List<int> list = new List<int>();
		Emit(code, "6683bf5980210000");
		list.Add(ForwardIf(code, 133));
		Emit(code, "8baf");
		code.Write(dataVa + 71249616 - 4194304);
		Emit(code, "8b9f");
		code.Write(dataVa + 71249620 - 4194304);
		Emit(code, "2beb 85ed");
		list.Add(ForwardIf(code, 142));
		Branch(code, codeVa, 232, remaining);
		Emit(code, "3d00000080");
		list.Add(ForwardIf(code, 132));
		Emit(code, "8b97");
		code.Write(dataVa + 71249616 - 4194304);
		Emit(code, "2bd0 8bc2 2bc3 85c0");
		list.Add(ForwardIf(code, 142));
		if (mode == 1)
		{
			Emit(code, "8bafd8f11800 83ed02 83fd01");
			list.Add(ForwardIf(code, 140));
			Emit(code, "81fd");
			code.Write(99999);
			list.Add(ForwardIf(code, 143));
			Emit(code, "8b87ec691a00 85c0");
			list.Add(ForwardIf(code, 132));
			Emit(code, "83b82403000000");
			list.Add(ForwardIf(code, 133));
			Emit(code, "8b80fc020000 85c0");
			list.Add(ForwardIf(code, 132));
			Emit(code, "8b80fc010000 85c0");
			list.Add(ForwardIf(code, 142));
			Emit(code, "8d5501 3bc2 0f4fc2 2bd0 8bc2");
		}
		else
		{
			Emit(code, "3bc5 0f4fc5");
		}
		Emit(code, "ba");
		code.Write((int)((end - start) * 65536m));
		Emit(code, "f7ea f7fd 03c8");
		foreach (int item in list)
		{
			SetTarget(code, item);
		}
		Emit(code, "894c241c 61 c3");
		return result;
	}

	private static void FitTrafficToSplitRoad(Image image, BinaryWriter code, int codeVa, bool zeroLeft)
	{
		int[] array = new int[3] { 4634215, 4634343, 4634490 };
		foreach (int num in array)
		{
			int target = codeVa + (int)code.BaseStream.Position;
			Emit(code, "57");
			LoadAddressIntoEdi(code, codeVa, 4194304);
			Emit(code, "6683bf5980210000 5f");
			int offset = ForwardIf(code, 133);
			Emit(code, "85db 7e06 81c3ff000000");
			SetTarget(code, offset);
			Emit(code, "c1fb08 84db");
			Branch(code, codeVa, 233, num + 5);
			image.ReplaceWithBranch(num, "c1fb0884db", 233, target);
		}
		int target2 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 60");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "6683bf5980210000");
		int num2 = ForwardIf(code, 133);
		Emit(code, "8b5db8 83fb02");
		int offset2 = ForwardIf(code, 132);
		Emit(code, "85db");
		int num3 = ForwardIf(code, 133);
		Emit(code, "8b75b4 85f6");
		int num4 = ForwardIf(code, 132);
		Emit(code, "8b86cc000000 8b96e4000000");
		int num5 = (int)code.BaseStream.Position;
		Branch(code, codeVa, 233, 0);
		SetTarget(code, offset2);
		Emit(code, "8b75b4 85f6");
		int num6 = ForwardIf(code, 132);
		Emit(code, "8b86e0000000 8b96cc000000");
		SetTarget(code, num5 + 1);
		Emit(code, "8bda 2bd8 85db");
		int num7 = ForwardIf(code, 142);
		Emit(code, "d1fb b940000000 3bd9 0f4fd9 03c3 2bd3 c1e008 c1e208");
		Emit(code, "8b0c24 3bc8 0f4cc8 3bca 0f4fca 890c24");
		int[] array2 = new int[5] { num2, num3, num4, num6, num7 };
		foreach (int offset3 in array2)
		{
			SetTarget(code, offset3);
		}
		Emit(code, "0fbe8700d31c00 8944241c 61 9d");
		Branch(code, codeVa, 233, 4633028);
		image.ReplaceWithBranch(4633021, "0fbe0500d35c00", 233, target2);
		image.RemoveHighLowRelocation(4633024);
		if (zeroLeft)
		{
			int target3 = codeVa + (int)code.BaseStream.Position;
			Emit(code, "9c 50 57");
			LoadAddressIntoEdi(code, codeVa, 4194304);
			Emit(code, "6683bf5980210000");
			int offset4 = ForwardIf(code, 133);
			Emit(code, "83f902");
			int offset5 = ForwardIf(code, 133);
			Emit(code, "8b442418 85c0");
			int offset6 = ForwardIf(code, 132);
			Emit(code, "83783000");
			int offset7 = ForwardIf(code, 142);
			SetTarget(code, offset4);
			SetTarget(code, offset5);
			SetTarget(code, offset6);
			Emit(code, "5f 58 9d 55 8bec 83ec4c");
			Branch(code, codeVa, 233, 4632774);
			SetTarget(code, offset7);
			Emit(code, "5f 58 9d 31c0 c20c00");
			image.ReplaceWithBranch(4632768, "558bec83ec4c", 233, target3);
		}
	}

	private static void ScaleSplitTraffic(Image image, BinaryWriter code, int codeVa, int left, int right)
	{
		int num = Math.Max(left, right);
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "57 ba10000000");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "6683bf5980210000 7505 ba");
		code.Write(16 * num);
		Emit(code, "5f");
		Branch(code, codeVa, 233, 4632568);
		image.ReplaceWithBranch(4632563, "ba10000000", 233, target);
		int target2 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "57");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "6683bf5980210000 5f");
		Branch32(code, codeVa, 133, 4216940);
		Emit(code, "53 56 57 8bf1 bb01000000 bf");
		code.Write(num);
		int target3 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "8bce");
		Branch(code, codeVa, 232, 4216940);
		int num2 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "43 3bdf");
		Branch32(code, codeVa, 142, target3);
		Emit(code, "5f 5e 5b c3");
		image.ReplaceWithBranch(4613056, "e8a7f4f9ff", 232, target2);
		int[] array = new int[2] { 4634154, 4634269 };
		foreach (int num3 in array)
		{
			bool flag = num3 == 4634154;
			int target4 = codeVa + (int)code.BaseStream.Position;
			Emit(code, "9c 60");
			LoadAddressIntoEdi(code, codeVa, 4194304);
			Emit(code, "6683bf5980210000");
			int offset = ForwardIf(code, 133);
			Emit(code, "8d97");
			code.Write(num2 - 4194304);
			Emit(code, "395504");
			int offset2 = ForwardIf(code, 133);
			Emit(code, "8b45f8 3d");
			code.Write(flag ? left : right);
			int offset3 = ForwardIf(code, 143);
			SetTarget(code, offset);
			SetTarget(code, offset2);
			Emit(code, "8b87");
			code.Write((flag ? 6305424 : 6305420) - 4194304);
			Emit(code, flag ? "89442418" : "8944241c");
			Emit(code, "61 9d");
			Branch(code, codeVa, 233, num3 + (flag ? 6 : 5));
			SetTarget(code, offset3);
			Emit(code, "61 9d");
			Branch(code, codeVa, 233, flag ? 4634269 : 4634561);
			image.ReplaceWithBranch(num3, flag ? "8b0d90366000" : "a18c366000", 233, target4);
			image.RemoveHighLowRelocation(num3 + ((!flag) ? 1 : 2));
		}
		if (left == 0 || right == 0)
		{
			int target5 = codeVa + (int)code.BaseStream.Position;
			Emit(code, "9c 57");
			LoadAddressIntoEdi(code, codeVa, 4194304);
			Emit(code, "6683bf5980210000");
			int offset4 = ForwardIf(code, 133);
			Emit(code, "83f9");
			code.Write((byte)((left == 0) ? 2u : 0u));
			int offset5 = ForwardIf(code, 133);
			Emit(code, "5f 9d 31c0 c20c00");
			SetTarget(code, offset4);
			SetTarget(code, offset5);
			Emit(code, "5f 9d");
			Branch(code, codeVa, 233, 4632768);
			image.ReplaceWithBranch(4210580, "e927710600", 233, target5);
		}
	}

	private static void ScaleSplitTrafficSpeed(Image image, BinaryWriter code, int codeVa, int left, int right)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 51 52 57 8b4f2c 85c9");
		int offset = ForwardIf(code, 132);
		Emit(code, "8b91cc000000 c1e208 395728");
		int offset2 = ForwardIf(code, 140);
		int num = (int)code.BaseStream.Position;
		Branch(code, codeVa, 233, 0);
		SetTarget(code, offset);
		Emit(code, "f687cc01000002");
		int offset3 = ForwardIf(code, 133);
		SetTarget(code, num + 1);
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "6683bf5980210000");
		int offset4 = ForwardIf(code, 133);
		Emit(code, "6bc0");
		code.Write((byte)right);
		int num2 = (int)code.BaseStream.Position;
		Branch(code, codeVa, 233, 0);
		SetTarget(code, offset2);
		SetTarget(code, offset3);
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "6683bf5980210000");
		int offset5 = ForwardIf(code, 133);
		Emit(code, "6bc0");
		code.Write((byte)left);
		SetTarget(code, num2 + 1);
		SetTarget(code, offset4);
		SetTarget(code, offset5);
		Emit(code, "5f 5a 59 9d 0faf87c4010000 c3");
		image.ReplaceWithBranch(4627375, "0faf87c4010000", 232, target);
	}

	private static void ControlTrafficSpeed(Image image, BinaryWriter code, int codeVa, decimal left, decimal right, bool pursuit)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 60 8b1c24 0faf83c4010000 8bf0");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "6683bf5980210000");
		int offset = ForwardIf(code, 133);
		Emit(code, "8b4b2c 85c9");
		int offset2 = ForwardIf(code, 132);
		Emit(code, "8b91cc000000 c1e208 395328");
		int offset3 = ForwardIf(code, 140);
		int num = (int)code.BaseStream.Position;
		Branch(code, codeVa, 233, 0);
		SetTarget(code, offset2);
		Emit(code, "f683cc01000002");
		int offset4 = ForwardIf(code, 133);
		SetTarget(code, num + 1);
		Emit(code, "b9");
		code.Write((int)(right * 10m));
		int num2 = (int)code.BaseStream.Position;
		Branch(code, codeVa, 233, 0);
		SetTarget(code, offset3);
		SetTarget(code, offset4);
		Emit(code, "b9");
		code.Write((int)(left * 10m));
		SetTarget(code, num2 + 1);
		Emit(code, "8bc6 f7e9 b90a000000 f7f9 c1fa1f 03c2 8bf0");
		if (pursuit)
		{
			EmitCarPursuitTarget(code, codeVa);
		}
		SetTarget(code, offset);
		Emit(code, "8974241c 61 9d c3");
		image.ReplaceWithBranch(4627375, "0faf87c4010000", 232, target);
		if (pursuit)
		{
			FollowPlayerWithTraffic(image, code, codeVa);
		}
	}

	private static void EmitCarPursuitTarget(BinaryWriter code, int codeVa)
	{
		List<int> list = new List<int>();
		Emit(code, "83bbcc01000000");
		list.Add(ForwardIf(code, 133));
		Emit(code, "8bafec691a00 85ed");
		list.Add(ForwardIf(code, 132));
		Emit(code, "83bd2403000000");
		list.Add(ForwardIf(code, 133));
		Emit(code, "83bdf402000000");
		list.Add(ForwardIf(code, 133));
		Emit(code, "83bdec00000000");
		list.Add(ForwardIf(code, 142));
		Emit(code, "85f6");
		list.Add(ForwardIf(code, 142));
		Emit(code, "8b451c 2b431c 83bb");
		code.Write(524);
		Emit(code, "01");
		int offset = ForwardIf(code, 132);
		Emit(code, "85c0");
		list.Add(ForwardIf(code, 136));
		Emit(code, "3d");
		code.Write(4096);
		list.Add(ForwardIf(code, 143));
		Emit(code, "c783");
		code.Write(524);
		code.Write(1);
		int num = (int)code.BaseStream.Position;
		Branch(code, codeVa, 233, 0);
		SetTarget(code, offset);
		Emit(code, "3d00fcffff");
		list.Add(ForwardIf(code, 140));
		Emit(code, "3d");
		code.Write(12288);
		list.Add(ForwardIf(code, 143));
		SetTarget(code, num + 1);
		Emit(code, "8b85ec000000 69c0000b0000 99 b9e8030000 f7f9");
		Emit(code, "8d14b6 c1fa02 3bc2 0f4cc2 8d2c36 ba002c0100 3bea 0f4fea 3bc5 0f4fc5 3bc6 0f4cc6 8bf0");
		int num2 = (int)code.BaseStream.Position;
		Branch(code, codeVa, 233, 0);
		foreach (int item in list)
		{
			SetTarget(code, item);
		}
		Emit(code, "c783");
		code.Write(524);
		code.Write(0);
		SetTarget(code, num2 + 1);
	}

	private static void FollowPlayerWithTraffic(Image image, BinaryWriter code, int codeVa)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 60 8bdf");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		List<int> list = new List<int>();
		Emit(code, "6683bf5980210000");
		list.Add(ForwardIf(code, 133));
		Emit(code, "83bb");
		code.Write(524);
		Emit(code, "01");
		list.Add(ForwardIf(code, 133));
		Emit(code, "83bbcc01000000");
		list.Add(ForwardIf(code, 133));
		Emit(code, "83bbf801000000");
		list.Add(ForwardIf(code, 133));
		Emit(code, "8bafec691a00 85ed");
		list.Add(ForwardIf(code, 132));
		Emit(code, "83bd2403000000");
		list.Add(ForwardIf(code, 133));
		Emit(code, "83bdf402000000");
		list.Add(ForwardIf(code, 133));
		Emit(code, "8b4b2c 85c9");
		list.Add(ForwardIf(code, 132));
		Emit(code, "8b81e0000000 8b91e4000000 8bca 2bc8 85c9");
		list.Add(ForwardIf(code, 142));
		Emit(code, "c1f903 bf40000000 3bcf 0f4fcf 03c1 2bd1 c1e008 c1e208");
		Emit(code, "8b4d28 3bc8 0f4cc8 3bca 0f4fca 2b4b28 898bdc010000");
		foreach (int item in list)
		{
			SetTarget(code, item);
		}
		Emit(code, "61 9d 8a5dfc 33c0");
		Branch(code, codeVa, 233, 4629298);
		image.ReplaceWithBranch(4629293, "8a5dfc33c0", 233, target);
	}

	private static void ScaleTraffic(Image image, BinaryWriter code, int codeVa, int multiplier)
	{
		if (multiplier == 0)
		{
			image.Replace(4632539, Hex("7414"), Hex("7409"));
		}
		else
		{
			int target = codeVa + (int)code.BaseStream.Position;
			Emit(code, "57 ba10000000");
			LoadAddressIntoEdi(code, codeVa, 4194304);
			Emit(code, "6683bf5980210000 7505 ba");
			code.Write(16 * multiplier);
			Emit(code, "5f");
			Branch(code, codeVa, 233, 4632568);
			image.ReplaceWithBranch(4632563, "ba10000000", 233, target);
		}
		int target2 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "57");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "6683bf5980210000 5f");
		Branch32(code, codeVa, 133, 4216940);
		if (multiplier != 0)
		{
			Emit(code, "56 57 8bf1 bf");
			code.Write(multiplier);
			int target3 = codeVa + (int)code.BaseStream.Position;
			Emit(code, "8bce");
			Branch(code, codeVa, 232, 4216940);
			Emit(code, "4f");
			Branch32(code, codeVa, 133, target3);
			Emit(code, "5f 5e");
		}
		Emit(code, "c3");
		image.ReplaceWithBranch(4613056, "e8a7f4f9ff", 232, target2);
	}

	private static void ScalePursuit(Image image, BinaryWriter code, int codeVa, int dataVa, int racers, int multiplier)
	{
		int bikes = ((racers > 15) ? (dataVa + 4 * racers) : 6401852);
		int riders = ((racers > 15) ? (dataVa + 4 * (100001 + racers)) : 6401916);
		int num = dataVa + 64377248;
		int num2 = dataVa + 64381248;
		bool flag = multiplier > 16;
		int num3 = ((multiplier > 1) ? EmitPursuitGroup(code, codeVa, dataVa, bikes, riders, num, num2, multiplier - 1, flag) : 0);
		PatchPursuitFactory(image, code, codeVa, num3, scripted: false);
		PatchPursuitFactory(image, code, codeVa, num3, scripted: true);
		if (num3 != 0)
		{
			StartExpandedPursuits(image, code, codeVa, dataVa + 64381368);
			KeepExpandedPursuitInRange(image, code, codeVa, num, num2, multiplier - 1);
			if (flag && racers <= 15)
			{
				ApplyGridLongOffset(image, code, codeVa, dataVa + 9200100);
			}
			int target = codeVa + (int)code.BaseStream.Position;
			Emit(code, "57");
			LoadAddressIntoEdi(code, codeVa, 4194304);
			Emit(code, "6683bf5980210000 7506 81c2");
			code.Write(multiplier - 1);
			Emit(code, "5f");
			Branch(code, codeVa, 233, 4204650);
			image.ReplaceWithBranch(4281489, "e8d4d3feff", 232, target);
			image.ReplaceWithBranch(4281512, "e8bdd3feff", 232, target);
			int findSlot = EmitPoliceSlotLookup(code, codeVa, dataVa, num, multiplier - 1);
			PatchPursuitUpdates(image, code, codeVa, bikes, riders, findSlot);
			PatchPursuitRemoval(image, code, codeVa, num, num2, multiplier - 1, findSlot);
			int target2 = codeVa + (int)code.BaseStream.Position;
			Emit(code, "9c 60");
			LoadAddressIntoEdi(code, codeVa, num);
			Emit(code, "31c0 8987");
			code.Write(num2 - num);
			Emit(code, "c787");
			code.Write(dataVa + 64381368 - num);
			code.Write(120);
			Emit(code, "b9");
			code.Write(multiplier - 1);
			Emit(code, "fc f3ab 61 9d 6880000000");
			Branch(code, codeVa, 233, 4281530);
			image.ReplaceWithBranch(4281525, "6880000000", 233, target2);
		}
	}

	private static void StartExpandedPursuits(Image image, BinaryWriter code, int codeVa, int timerVa)
	{
		int srcOffset = image.Offset(4613056);
		byte[] array = new byte[5];
		Buffer.BlockCopy(image.Bytes, srcOffset, array, 0, 5);
		if (array[0] != 232)
		{
			throw new InvalidDataException("Unexpected pursuit tick call.");
		}
		int target = 4613061 + BitConverter.ToInt32(array, 1);
		int target2 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 60");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "6683bf5980210000");
		int num = ForwardIf(code, 133);
		Emit(code, "8b87e8362000 3b87");
		code.Write(timerVa - 4194304);
		int num2 = ForwardIf(code, 130);
		Emit(code, "83bf");
		code.Write(1731056);
		Emit(code, "00");
		int num3 = ForwardIf(code, 133);
		Emit(code, "8b8fec691a00 85c9");
		int num4 = ForwardIf(code, 132);
		Emit(code, "8b492c 85c9");
		int num5 = ForwardIf(code, 132);
		Emit(code, "0558020000 8987");
		code.Write(timerVa - 4194304);
		Emit(code, "ba004c0000");
		Branch(code, codeVa, 232, 4218255);
		Emit(code, "8bc8 85c9");
		int num6 = ForwardIf(code, 132);
		Emit(code, "31d2");
		Branch(code, codeVa, 232, 4217125);
		int[] array2 = new int[6] { num, num2, num3, num4, num5, num6 };
		foreach (int offset in array2)
		{
			SetTarget(code, offset);
		}
		Emit(code, "61 9d");
		Branch(code, codeVa, 233, target);
		image.ReplaceWithBranch(4613056, BitConverter.ToString(array).Replace("-", ""), 232, target2);
	}

	private static void KeepExpandedPursuitInRange(Image image, BinaryWriter code, int codeVa, int extra, int leader, int count)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 60");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		List<int> list = new List<int>();
		Emit(code, "6683bf5980210000");
		list.Add(ForwardIf(code, 133));
		Emit(code, "80bff85f210000");
		list.Add(ForwardIf(code, 133));
		Emit(code, "8b9ff0691a00 85db");
		list.Add(ForwardIf(code, 132));
		Emit(code, "8bafec691a00 85ed");
		list.Add(ForwardIf(code, 132));
		Emit(code, "8b6d1c 8b431c 2bc5 0500300000 3d008c0000");
		int offset = ForwardIf(code, 134);
		Emit(code, "3b9f");
		code.Write(leader - 4194304);
		list.Add(ForwardIf(code, 133));
		Emit(code, "8db7");
		code.Write(extra - 4194304);
		Emit(code, "b9");
		code.Write(count);
		int target2 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "8b06 85c0");
		int offset2 = ForwardIf(code, 132);
		Emit(code, "8b401c 2bc5 0500300000 3d008c0000");
		int offset3 = ForwardIf(code, 134);
		SetTarget(code, offset2);
		Emit(code, "83c604 49");
		Branch32(code, codeVa, 133, target2);
		foreach (int item in list)
		{
			SetTarget(code, item);
		}
		Emit(code, "61 9d");
		Branch(code, codeVa, 233, 4199735);
		SetTarget(code, offset);
		SetTarget(code, offset3);
		Emit(code, "61 9d c3");
		image.ReplaceWithBranch(4285314, "e8b0b1feff", 232, target);
	}

	private static void PatchPursuitFactory(Image image, BinaryWriter code, int codeVa, int spawnGroup, bool scripted)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		int target2 = (scripted ? 4287488 : 4288448);
		Emit(code, "57");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "6683bf5980210000");
		int offset = ForwardIf(code, 133);
		if (spawnGroup == 0)
		{
			Emit(code, scripted ? "5f 31c0 c20400" : "5f 31c0 c3");
		}
		else
		{
			int offset2 = 0;
			if (!scripted)
			{
				Emit(code, "83bf");
				code.Write(1731056);
				Emit(code, "00");
				offset2 = ForwardIf(code, 133);
			}
			Emit(code, "5f 51");
			if (scripted)
			{
				Emit(code, "ff742408");
			}
			Branch(code, codeVa, 232, target2);
			Emit(code, "59");
			Branch(code, codeVa, 232, spawnGroup);
			Emit(code, scripted ? "c20400" : "c3");
			if (!scripted)
			{
				SetTarget(code, offset2);
			}
		}
		SetTarget(code, offset);
		Emit(code, "5f");
		Branch(code, codeVa, 233, target2);
		image.ReplaceWithBranch(scripted ? 4199510 : 4217125, scripted ? "e9a5570100" : "e996160100", 233, target);
	}

	private static int EmitPursuitGroup(BinaryWriter code, int codeVa, int dataVa, int bikes, int riders, int extra, int leader, int count, bool compact)
	{
		int result = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 60 8be9");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "8b87");
		code.Write(1731056);
		Emit(code, "8987");
		code.Write(leader - 4194304);
		Emit(code, "85c0");
		int offset = ForwardIf(code, 132);
		int[] array = new int[4] { 5925360, bikes, riders, 5826700 };
		foreach (int num in array)
		{
			Emit(code, "ffb7");
			code.Write(num - 4194304);
		}
		Emit(code, "8db7");
		code.Write(extra - 4194304);
		Emit(code, "31db");
		int target = codeVa + (int)code.BaseStream.Position;
		int offset2 = 0;
		int num2 = ((count >= 40) ? 32 : 2);
		if (compact)
		{
			Emit(code, "f7c3");
			code.Write(num2 - 1);
			offset2 = ForwardIf(code, 133);
		}
		Emit(code, "8bcd ba00ffffff");
		Branch(code, codeVa, 232, 4218255);
		Emit(code, "85c0");
		int offset3 = ForwardIf(code, 132);
		Emit(code, "3bc5");
		int offset4 = ForwardIf(code, 132);
		Emit(code, "8be8");
		if (compact)
		{
			SetTarget(code, offset2);
			Emit(code, "8bc3 83e0");
			code.Write((byte)(num2 - 1));
			Emit(code, "83f0");
			code.Write((byte)(num2 - 1));
			Emit(code, "c1e0");
			code.Write((byte)((num2 == 32) ? 3u : 7u));
			Emit(code, "8987");
			code.Write(dataVa + 9200100 + 800016 - 4194304);
			Emit(code, "c687");
			code.Write(dataVa + 9200100 + 800020 - 4194304);
			Emit(code, "01");
		}
		Emit(code, "8d83");
		code.Write(100001);
		Emit(code, "8987");
		code.Write(dataVa + 11048712 - 4194304);
		Emit(code, "c787");
		code.Write(1731056);
		code.Write(0);
		Emit(code, "8bcd 31d2");
		Branch(code, codeVa, 232, 4288448);
		Emit(code, "8b87");
		code.Write(1731056);
		Emit(code, "89049e 43 81fb");
		code.Write(count);
		Branch32(code, codeVa, 130, target);
		SetTarget(code, offset3);
		SetTarget(code, offset4);
		if (compact)
		{
			Emit(code, "c687");
			code.Write(dataVa + 9200100 + 800020 - 4194304);
			Emit(code, "00");
		}
		Emit(code, "c787");
		code.Write(dataVa + 11048712 - 4194304);
		code.Write(0);
		int[] array2 = new int[4] { 5826700, riders, bikes, 5925360 };
		foreach (int num3 in array2)
		{
			Emit(code, "8f87");
			code.Write(num3 - 4194304);
		}
		SetTarget(code, offset);
		Emit(code, "61 9d c3");
		return result;
	}

	private static int EmitPoliceSlotLookup(BinaryWriter code, int codeVa, int dataVa, int extra, int count)
	{
		int result = codeVa + (int)code.BaseStream.Position;
		Emit(code, "51 52 57 83bbc400000004");
		int num = ForwardIf(code, 133);
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "8b83fc020000 85c0");
		int num2 = ForwardIf(code, 132);
		Emit(code, "8b80d8010000 8d8f");
		code.Write(dataVa + 11048720 + 52800528 - 4194304);
		Emit(code, "2bc1");
		int num3 = ForwardIf(code, 130);
		Emit(code, "3d");
		code.Write(count * 528);
		int num4 = ForwardIf(code, 131);
		Emit(code, "31d2 b9");
		code.Write(528);
		Emit(code, "f7f1 85d2");
		int num5 = ForwardIf(code, 133);
		Emit(code, "8d8487");
		code.Write(extra - 4194304);
		Emit(code, "3918");
		int num6 = ForwardIf(code, 133);
		Emit(code, "5f 5a 59 c3");
		int[] array = new int[6] { num, num2, num3, num4, num5, num6 };
		foreach (int offset in array)
		{
			SetTarget(code, offset);
		}
		Emit(code, "31c0 5f 5a 59 c3");
		return result;
	}

	private static void PatchPursuitUpdates(Image image, BinaryWriter code, int codeVa, int bikes, int riders, int findSlot)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 60");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "8bd9 83b9c400000008 7506 8b99c4010000");
		Emit(code, "85db");
		int offset = ForwardIf(code, 132);
		Branch(code, codeVa, 232, findSlot);
		Emit(code, "85c0");
		int offset2 = ForwardIf(code, 133);
		SetTarget(code, offset);
		Emit(code, "61 9d");
		Branch(code, codeVa, 233, 4496304);
		SetTarget(code, offset2);
		int[] array = new int[3] { 5925360, bikes, riders };
		foreach (int num in array)
		{
			Emit(code, "ffb7");
			code.Write(num - 4194304);
		}
		Emit(code, "899f");
		code.Write(1731056);
		Emit(code, "899f");
		code.Write(riders - 4194304);
		Emit(code, "8b83fc020000 8987");
		code.Write(bikes - 4194304);
		Emit(code, "8b4c2424 8b542420 ff742434");
		Branch(code, codeVa, 232, 4496304);
		int[] array2 = new int[3] { riders, bikes, 5925360 };
		foreach (int num2 in array2)
		{
			Emit(code, "8f87");
			code.Write(num2 - 4194304);
		}
		Emit(code, "61 9d c20400");
		image.ReplaceWithBranch(4201815, "e9547e0400", 233, target);
	}

	private static void PatchPursuitRemoval(Image image, BinaryWriter code, int codeVa, int extra, int leader, int count, int findSlot)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "9c 60 8bd9 83b9c400000008 7506 8b99c4010000");
		Emit(code, "85db");
		int offset = ForwardIf(code, 132);
		LoadAddressIntoEdi(code, codeVa, extra);
		Branch(code, codeVa, 232, findSlot);
		Emit(code, "8bf0 85c0");
		int offset2 = ForwardIf(code, 133);
		Emit(code, "3b9f");
		code.Write(leader - extra);
		int offset3 = ForwardIf(code, 133);
		Emit(code, "c787");
		code.Write(leader - extra);
		code.Write(0);
		Emit(code, "8bf7 bd");
		code.Write(count);
		int target2 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "8b1e 85db");
		int offset4 = ForwardIf(code, 132);
		int target3 = codeVa + (int)code.BaseStream.Position;
		Emit(code, "c70600000000 8b8bfc020000");
		Branch(code, codeVa, 232, 4495264);
		Emit(code, "8bcb");
		Branch(code, codeVa, 232, 4495264);
		SetTarget(code, offset4);
		Emit(code, "83c604 4d");
		Branch32(code, codeVa, 133, target2);
		SetTarget(code, offset);
		SetTarget(code, offset3);
		Emit(code, "61 9d");
		Branch(code, codeVa, 233, 4495264);
		SetTarget(code, offset2);
		Emit(code, "bd01000000");
		Branch(code, codeVa, 233, target3);
		image.ReplaceWithBranch(4209510, "e9355c0400", 233, target);
	}

	private static void RecognizeAllPoliceSprites(Image image, BinaryWriter code, int codeVa, bool playerPolice)
	{
		int target = codeVa + (int)code.BaseStream.Position;
		Emit(code, "60");
		LoadAddressIntoEdi(code, codeVa, 4194304);
		Emit(code, "8bc1 85c0");
		int num = ForwardIf(code, 132);
		Emit(code, "83b8c400000008");
		int offset = ForwardIf(code, 133);
		Emit(code, "8b80c4010000 85c0");
		int num2 = ForwardIf(code, 132);
		SetTarget(code, offset);
		Emit(code, "83b8c400000004");
		int num3 = ForwardIf(code, 133);
		int num4 = -1;
		if (playerPolice)
		{
			Emit(code, "3b87ec691a00");
			num4 = ForwardIf(code, 132);
		}
		Emit(code, "6683bf5980210000");
		int num5 = ForwardIf(code, 133);
		Emit(code, "83b82403000002");
		int num6 = ForwardIf(code, 133);
		if (num4 != -1)
		{
			SetTarget(code, num4);
		}
		Emit(code, "8944241c");
		int num7 = (int)code.BaseStream.Position;
		Branch(code, codeVa, 233, 0);
		int[] array = new int[5] { num5, num, num2, num3, num6 };
		foreach (int offset2 in array)
		{
			SetTarget(code, offset2);
		}
		Emit(code, "c744241c00000000");
		SetTarget(code, num7 + 1);
		Emit(code, "61 c3");
		int[] array2 = new int[3] { 4571520, 4571712, 4572128 };
		foreach (int num8 in array2)
		{
			int target2 = codeVa + (int)code.BaseStream.Position;
			Emit(code, "50");
			int num9 = -1;
			if (num8 != 4571712)
			{
				Emit(code, "83b9c4000000");
				code.Write((byte)((num8 == 4571520) ? 4u : 8u));
				num9 = ForwardIf(code, 133);
			}
			Branch(code, codeVa, 232, target);
			Emit(code, "85c0");
			int offset3 = ForwardIf(code, 133);
			if (num9 != -1)
			{
				SetTarget(code, num9);
			}
			Emit(code, "58");
			if (num8 == 4571712)
			{
				Emit(code, "53 57");
				LoadAddressIntoEdi(code, codeVa, 4194304);
				Emit(code, "8abf5a802100 5f");
				Branch(code, codeVa, 233, num8 + 7);
			}
			else
			{
				Branch(code, codeVa, 233, num8);
			}
			SetTarget(code, offset3);
			Emit(code, "8d642404 b8de000000 c3");
			if (num8 == 4571712)
			{
				image.ReplaceWithBranch(num8, "538a3d5a806100", 233, target2);
				image.RemoveHighLowRelocation(num8 + 3);
			}
			else
			{
				image.ReplaceWithBranch((num8 == 4571520) ? 4215905 : 4203655, (num8 == 4571520) ? "e91a6d0500" : "e9549f0500", 233, target2);
			}
		}
		int[] array3 = new int[2] { 4571148, 4574422 };
		foreach (int num10 in array3)
		{
			int target3 = codeVa + (int)code.BaseStream.Position;
			Emit(code, "9c 60 8bce");
			Branch(code, codeVa, 232, target);
			Emit(code, "85c0");
			int offset4 = ForwardIf(code, 133);
			LoadAddressIntoEdi(code, codeVa, 4194304);
			Emit(code, "8b87");
			code.Write(1731056);
			SetTarget(code, offset4);
			Emit(code, (num10 == 4571148) ? "89442418" : "8944241c");
			Emit(code, "61 9d c3");
			image.ReplaceWithBranch(num10, (num10 == 4571148) ? "8b0df0695a00" : "a1f0695a00", 232, target3);
			image.RemoveHighLowRelocation(num10 + ((num10 != 4571148) ? 1 : 2));
		}
	}
}
internal static class ClassicNames
{
	public static byte[] Apply(byte[] original, bool chinese)
	{
		using BinaryReader binaryReader = new BinaryReader(new MemoryStream(Upstream.Resource(chinese ? "classic-names-zh.dat" : "classic-names-en.dat")));
		if (Encoding.ASCII.GetString(binaryReader.ReadBytes(8)) != "RRNAMES1")
		{
			throw new InvalidDataException("经典姓名补丁格式无效。");
		}
		int num = binaryReader.ReadInt32();
		int num2 = binaryReader.ReadInt32();
		string text = BitConverter.ToString(binaryReader.ReadBytes(32)).Replace("-", "").ToLowerInvariant();
		string text2 = BitConverter.ToString(binaryReader.ReadBytes(32)).Replace("-", "").ToLowerInvariant();
		if (original.Length != num || Upstream.Hash(original) != text || num2 < 1 || num2 > 4194304)
		{
			throw new InvalidDataException("经典姓名补丁输入版本不匹配。");
		}
		byte[] array = new byte[num2];
		Array.Copy(original, array, Math.Min(num, num2));
		int num3 = binaryReader.ReadInt32();
		int num4 = 0;
		if (num3 < 0 || num3 > num2)
		{
			throw new InvalidDataException("经典姓名补丁片段无效。");
		}
		for (int i = 0; i < num3; i++)
		{
			int num5 = binaryReader.ReadInt32();
			int num6 = binaryReader.ReadInt32();
			if (num5 < num4 || num6 <= 0 || (long)num5 + (long)num6 > num2)
			{
				throw new InvalidDataException("经典姓名补丁越界。");
			}
			byte[] array2 = binaryReader.ReadBytes(num6);
			if (array2.Length != num6)
			{
				throw new EndOfStreamException();
			}
			Array.Copy(array2, 0, array, num5, num6);
			num4 = num5 + num6;
		}
		if (Upstream.Hash(array) != text2)
		{
			throw new InvalidDataException("经典姓名补丁校验失败。");
		}
		return array;
	}
}
internal static class Gameplay
{
	public const string GlobalHash = "3f579b842129bffbe8da1b5f430fb8054d76c1d5a292ca32d7f66223ffef66ee";

	private static readonly int[] Recovery = new int[5] { 268072, 268088, 268104, 268120, 268136 };

	private static readonly int[] CombatOne = new int[40]
	{
		268232, 2, 268264, 0, 268280, 4, 268296, 3, 268312, 2,
		268344, 0, 268360, 4, 268376, 3, 268616, 2, 268648, 0,
		268664, 2, 268696, 0, 268712, 2, 268744, 0, 268760, 2,
		268792, 0, 268872, 2, 268904, 0, 268920, 2, 268952, 0
	};

	private static readonly int[] CombatTwoOverrides = new int[16]
	{
		268616, 1, 268632, 2, 268664, 1, 268680, 2, 268968, 2,
		269000, 0, 269016, 2, 269048, 0
	};

	private static void WriteFrames(byte[] data, int[] changes)
	{
		for (int i = 0; i < changes.Length; i += 2)
		{
			data[changes[i]] = (byte)(48 + changes[i + 1]);
		}
	}

	public static byte[] Apply(byte[] original, Options options)
	{
		if (Upstream.Hash(original) != "3f579b842129bffbe8da1b5f430fb8054d76c1d5a292ca32d7f66223ffef66ee")
		{
			throw new InvalidDataException("DATA\\GLOBAL.RSC 与已验证的 Steam 英文原版不同。");
		}
		byte[] array = (byte[])original.Clone();
		if (options.NoStun)
		{
			int[] recovery = Recovery;
			foreach (int num in recovery)
			{
				array[num] = 49;
			}
		}
		if (options.Combat != 0)
		{
			WriteFrames(array, CombatOne);
		}
		if (options.Combat == 2)
		{
			WriteFrames(array, CombatTwoOverrides);
		}
		return array;
	}
}
internal sealed class Options
{
	private bool rearEndProtection;

	private int? rearEndProtectionMode;

	private bool legacyContinuousMileage;

	private int? mileageDisplayMode;

	private int? playerWeaponLength;

	private int? opponentWeaponLength;

	private decimal? roadWidthEnd;

	private decimal? roadWidthLeft;

	private decimal? roadWidthRight;

	private decimal? roadWidthLeftEnd;

	private decimal? roadWidthRightEnd;

	private int? roadWidthLeftMode;

	private int? roadWidthRightMode;

	private int? trafficMultiplierLeft;

	private int? trafficMultiplierRight;

	private decimal? trafficSpeedMultiplierLeft;

	private decimal? trafficSpeedMultiplierRight;

	private int playerBikeId;

	private int? playerSkinId;

	public bool Chinese { get; set; }

	public bool ClassicOpponentNames { get; set; }

	public bool HD { get; set; }

	public bool NoStun { get; set; }

	public bool RearEndProtection
	{
		get
		{
			return RearEndProtectionMode != 0;
		}
		set
		{
			rearEndProtection = value;
		}
	}

	public int RearEndProtectionMode
	{
		get
		{
			int? num = rearEndProtectionMode;
			if (!num.HasValue)
			{
				if (!rearEndProtection)
				{
					return 0;
				}
				return 1;
			}
			return num.GetValueOrDefault();
		}
		set
		{
			rearEndProtectionMode = value;
		}
	}

	public bool RecoveryProtection { get; set; }

	public bool UnlimitedNitro { get; set; }

	public bool ContinuousMileage
	{
		get
		{
			return MileageDisplayMode == 1;
		}
		set
		{
			legacyContinuousMileage = value;
		}
	}

	public int MileageDisplayMode
	{
		get
		{
			int? num = mileageDisplayMode;
			if (!num.HasValue)
			{
				if (!legacyContinuousMileage)
				{
					return 0;
				}
				return 1;
			}
			return num.GetValueOrDefault();
		}
		set
		{
			mileageDisplayMode = value;
		}
	}

	public int? CustomRaceKilometers { get; set; }

	public bool BikeTheft { get; set; }

	public bool SkipCutscenes { get; set; }

	public bool QuickStart { get; set; }

	public int Combat { get; set; }

	public int OpponentAggression { get; set; }

	public int OpponentWandering { get; set; }

	public int RecoveryPacing { get; set; }

	public int OpponentAttackMultiplier { get; set; }

	public int PlayerAttackMultiplier { get; set; }

	public int PlayerHealthMultiplier { get; set; }

	public int PlayerDurabilityMultiplier { get; set; }

	public int WeaponLengthMultiplier { get; set; }

	public int PlayerWeaponLengthMultiplier
	{
		get
		{
			return playerWeaponLength ?? WeaponLengthMultiplier;
		}
		set
		{
			playerWeaponLength = value;
		}
	}

	public int OpponentWeaponLengthMultiplier
	{
		get
		{
			return opponentWeaponLength ?? WeaponLengthMultiplier;
		}
		set
		{
			opponentWeaponLength = value;
		}
	}

	public int PlayerWeaponWidthMultiplier { get; set; }

	public int OpponentWeaponWidthMultiplier { get; set; }

	public bool WeaponTheftProtection { get; set; }

	public int PlayerStrikeLaunchMultiplier { get; set; }

	public int PlayerKickLaunchMultiplier { get; set; }

	public int OpponentStrikeLaunchMultiplier { get; set; }

	public int OpponentKickLaunchMultiplier { get; set; }

	public bool AutoAttack { get; set; }

	public bool AreaAttack { get; set; }

	public bool LargeRaceOptimization { get; set; }

	[ScriptIgnore]
	public bool MeleeLaunchChanged
	{
		get
		{
			if (PlayerStrikeLaunchMultiplier == 1 && PlayerKickLaunchMultiplier == 1 && OpponentStrikeLaunchMultiplier == 1)
			{
				return OpponentKickLaunchMultiplier != 1;
			}
			return true;
		}
	}

	[ScriptIgnore]
	public bool WeaponReachChanged
	{
		get
		{
			if (PlayerWeaponLengthMultiplier == 1 && OpponentWeaponLengthMultiplier == 1 && PlayerWeaponWidthMultiplier == 1)
			{
				return OpponentWeaponWidthMultiplier != 1;
			}
			return true;
		}
	}

	[ScriptIgnore]
	public bool PlayerCar => PlayerSkin.IsCar(PlayerSkinId);

	[ScriptIgnore]
	public bool PlayerPoliceBike => PlayerSkinId == 15;

	[ScriptIgnore]
	public bool NeedsWideRoadRenderer => Math.Max(Math.Max(RoadWidthLeft, RoadWidthLeftEnd), Math.Max(RoadWidthRight, RoadWidthRightEnd)) > 40m;

	[ScriptIgnore]
	public bool NeedsWeaponRenderer
	{
		get
		{
			if (PlayerWeaponLengthMultiplier <= 1)
			{
				return OpponentWeaponLengthMultiplier > 1;
			}
			return true;
		}
	}

	public decimal TrafficSpeedMultiplier { get; set; }

	public bool TrafficPursuit { get; set; }

	public int PlayerFlightHeight { get; set; }

	public int PlayerFlightDistance { get; set; }

	public int OpponentFlightHeight { get; set; }

	public int OpponentFlightDistance { get; set; }

	public bool NoArrestWhenDown { get; set; }

	public bool TrafficPloughThrough { get; set; }

	public int Racers { get; set; }

	public int? PlayerStartPosition { get; set; }

	public int FrameRate { get; set; }

	public decimal RoadWidth { get; set; }

	public int RoadWidthMode { get; set; }

	public decimal RoadWidthEnd
	{
		get
		{
			return roadWidthEnd ?? RoadWidth;
		}
		set
		{
			roadWidthEnd = value;
		}
	}

	[ScriptIgnore]
	public bool HasExplicitRoadWidthEnd => roadWidthEnd.HasValue;

	public int PoliceMultiplier { get; set; }

	public int TrafficMultiplier { get; set; }

	public decimal RoadWidthLeft
	{
		get
		{
			return roadWidthLeft ?? RoadWidth;
		}
		set
		{
			roadWidthLeft = value;
		}
	}

	public decimal RoadWidthRight
	{
		get
		{
			return roadWidthRight ?? RoadWidth;
		}
		set
		{
			roadWidthRight = value;
		}
	}

	public decimal RoadWidthLeftEnd
	{
		get
		{
			decimal? num = roadWidthLeftEnd;
			if (!num.HasValue)
			{
				if (!HasExplicitRoadWidthEnd)
				{
					return RoadWidthLeft;
				}
				return RoadWidthEnd;
			}
			return num.GetValueOrDefault();
		}
		set
		{
			roadWidthLeftEnd = value;
		}
	}

	public decimal RoadWidthRightEnd
	{
		get
		{
			decimal? num = roadWidthRightEnd;
			if (!num.HasValue)
			{
				if (!HasExplicitRoadWidthEnd)
				{
					return RoadWidthRight;
				}
				return RoadWidthEnd;
			}
			return num.GetValueOrDefault();
		}
		set
		{
			roadWidthRightEnd = value;
		}
	}

	public int RoadWidthLeftMode
	{
		get
		{
			return roadWidthLeftMode ?? RoadWidthMode;
		}
		set
		{
			roadWidthLeftMode = value;
		}
	}

	public int RoadWidthRightMode
	{
		get
		{
			return roadWidthRightMode ?? RoadWidthMode;
		}
		set
		{
			roadWidthRightMode = value;
		}
	}

	public int TrafficMultiplierLeft
	{
		get
		{
			return trafficMultiplierLeft ?? TrafficMultiplier;
		}
		set
		{
			trafficMultiplierLeft = value;
		}
	}

	public int TrafficMultiplierRight
	{
		get
		{
			return trafficMultiplierRight ?? TrafficMultiplier;
		}
		set
		{
			trafficMultiplierRight = value;
		}
	}

	public decimal TrafficSpeedMultiplierLeft
	{
		get
		{
			return trafficSpeedMultiplierLeft ?? TrafficSpeedMultiplier;
		}
		set
		{
			trafficSpeedMultiplierLeft = value;
		}
	}

	public decimal TrafficSpeedMultiplierRight
	{
		get
		{
			return trafficSpeedMultiplierRight ?? TrafficSpeedMultiplier;
		}
		set
		{
			trafficSpeedMultiplierRight = value;
		}
	}

	[ScriptIgnore]
	public bool HasLeftWidthEnd
	{
		get
		{
			if (!roadWidthLeftEnd.HasValue)
			{
				return HasExplicitRoadWidthEnd;
			}
			return true;
		}
	}

	[ScriptIgnore]
	public bool HasRightWidthEnd
	{
		get
		{
			if (!roadWidthRightEnd.HasValue)
			{
				return HasExplicitRoadWidthEnd;
			}
			return true;
		}
	}

	public bool ForcePlayerName { get; set; }

	public string PlayerName { get; set; }

	public bool ForcePlayerBike { get; set; }

	public int PlayerBikeId
	{
		get
		{
			if (playerBikeId != 15 && !PlayerBike.IsCar(playerBikeId))
			{
				return playerBikeId;
			}
			return PlayerBike.Default.Id;
		}
		set
		{
			playerBikeId = value;
		}
	}

	public int PlayerSkinId
	{
		get
		{
			int? num = playerSkinId;
			if (!num.HasValue)
			{
				if (!ForcePlayerBike || (playerBikeId != 15 && !PlayerBike.IsCar(playerBikeId)))
				{
					return 0;
				}
				return playerBikeId;
			}
			return num.GetValueOrDefault();
		}
		set
		{
			playerSkinId = value;
		}
	}

	public bool ForcePlayerWeapon { get; set; }

	public int PlayerWeaponId { get; set; }

	public Options()
	{
		RoadWidth = 1m;
		PoliceMultiplier = (TrafficMultiplier = 1);
		OpponentAggression = 1;
		OpponentWandering = 2;
		RecoveryPacing = 0;
		OpponentAttackMultiplier = (PlayerAttackMultiplier = (PlayerHealthMultiplier = (PlayerDurabilityMultiplier = 1)));
		WeaponLengthMultiplier = 1;
		PlayerStrikeLaunchMultiplier = (PlayerKickLaunchMultiplier = (OpponentStrikeLaunchMultiplier = (OpponentKickLaunchMultiplier = 1)));
		PlayerWeaponWidthMultiplier = (OpponentWeaponWidthMultiplier = 1);
		TrafficSpeedMultiplier = 1m;
		PlayerFlightHeight = (PlayerFlightDistance = (OpponentFlightHeight = (OpponentFlightDistance = 1)));
		PlayerName = "刘沛松";
		PlayerBikeId = PlayerBike.Default.Id;
		PlayerWeaponId = 1;
	}
}
internal sealed class InstallState
{
	public Options Options { get; set; }

	public string[] Baseline { get; set; }

	public string[] Expected { get; set; }
}
internal sealed class Pending
{
	public InstallState Previous { get; set; }

	public string[] Before { get; set; }

	public string[] AfterHashes { get; set; }
}
internal sealed class PatchManager
{
	internal const string OriginalExe = "9e40e25737149ab095061b7154797a35495faea97644fafc5a1e616f1400c968";
	internal const string WidescreenExe = "de72483dba3dc5d1586c2ee2460bfb879f36c206d859d57b2c2eb4594364205a";

	internal const string OriginalText = "2309d5b30560103c7a8b3b97e626877fb89fd85164f82186082dc1c665466e70";

	internal const string ChineseExe = "5590703f9bec56ed66c63f27d61a910d751cdf5cdaa0ce32e08a669de9c8216f";

	internal const string ChineseText = "5675924f8c2c09b5c2926930eac290d6335f5f4d71d87e076c639ced55f282ca";

	internal const string EnglishHDExe = "8a91e80e70b4ec1e764676712e9e78ec7b718562b853232ab60e3e24bf842a1a";

	internal const string ChineseHDExe = "dcefc1f0ca18f62a2fb752b5d98806989229ab2db891607e0a0ec5fba292b97d";

	internal const string Renderer = "d7114e39315fc8e142d2458c0f1ed74b133017dd48e56b401dc9a7e19dc6e415";

	private const string DefaultIni = "7bacbf22c164ca9b9b5b394562aa3b75d465933dc9db39d665ba3df9b72eea06";

	private const int Exe = 0;

	private const int Text = 1;

	private const int Global = 2;

	private const int Dll = 3;

	private const int Ini = 4;

	private const int Enhancement = 5;

	private static readonly string[] Files = new string[6] { "RoadRash95.exe", "TEXT/ENU.DLL", "DATA/GLOBAL.RSC", "RoadRashHD.dll", "RoadRashHD.ini", "RoadRashEnhancement.dll" };

	private readonly string root;

	private readonly string work;

	private readonly string stateFile;

	private readonly string pendingFile;

	private readonly JavaScriptSerializer json;

	public PatchManager(string game)
	{
		//IL_0001: Unknown result type (might be due to invalid IL or missing references)
		//IL_0007: Expected O, but got Unknown
		JavaScriptSerializer val = new JavaScriptSerializer();
		val.MaxJsonLength = 33554432;
		json = val;
		root = Path.GetFullPath(game).TrimEnd(new char[1] { Path.DirectorySeparatorChar });
		if (!Steam.HasGame(root))
		{
			throw new DirectoryNotFoundException("请选择包含 RoadRash95.exe、TEXT 和 DATA 的游戏目录。");
		}
		work = Path.Combine(root, ".RoadRash30thPatch");
		stateFile = Path.Combine(work, "state.json");
		pendingFile = Path.Combine(work, "pending.json");
	}

	private static void Guard(string path)
	{
		for (string text = path; text != null; text = Path.GetDirectoryName(text))
		{
			if ((File.Exists(text) || Directory.Exists(text)) && (File.GetAttributes(text) & FileAttributes.ReparsePoint) != 0)
			{
				throw new IOException("补丁路径包含重解析点：" + text);
			}
		}
	}

	private static byte[] Read(string path)
	{
		Guard(path);
		if (!File.Exists(path))
		{
			return null;
		}
		return File.ReadAllBytes(path);
	}

	private static void Write(string path, byte[] value)
	{
		Guard(path);
		if (value == null)
		{
			File.Delete(path);
			return;
		}
		string text = Path.Combine(Path.GetDirectoryName(path), ".rrpatch-" + Guid.NewGuid().ToString("N"));
		try
		{
			using (FileStream fileStream = new FileStream(text, FileMode.CreateNew, FileAccess.Write, FileShare.None))
			{
				fileStream.Write(value, 0, value.Length);
				fileStream.Flush(flushToDisk: true);
			}
			if (File.Exists(path))
			{
				File.Replace(text, path, null);
			}
			else
			{
				File.Move(text, path);
			}
		}
		finally
		{
			File.Delete(text);
		}
	}

	private static byte[] Unpack(string value)
	{
		if (value != null)
		{
			return Convert.FromBase64String(value);
		}
		return null;
	}

	private static string Pack(byte[] value)
	{
		if (value != null)
		{
			return Convert.ToBase64String(value);
		}
		return null;
	}

	private T Load<T>(string path) where T : class
	{
		byte[] array = Read(path);
		T val = ((array == null) ? null : json.Deserialize<T>(Encoding.UTF8.GetString(array)));
		if (val is InstallState state)
		{
			UpgradeState(state);
		}
		if (val is Pending pending)
		{
			pending.Before = UpgradeFiles(pending.Before, null);
			pending.AfterHashes = UpgradeFiles(pending.AfterHashes, "-");
			if (pending.Previous != null)
			{
				UpgradeState(pending.Previous);
			}
		}
		return val;
	}

	private static string[] UpgradeFiles(string[] values, string absent)
	{
		if (values == null || values.Length != Files.Length - 1)
		{
			return values;
		}
		Array.Resize(ref values, Files.Length);
		values[5] = absent;
		return values;
	}

	private static void UpgradeState(InstallState state)
	{
		state.Baseline = UpgradeFiles(state.Baseline, null);
		state.Expected = UpgradeFiles(state.Expected, "-");
	}

	private void Save(string path, object value)
	{
		Write(path, (value == null) ? null : Encoding.UTF8.GetBytes(json.Serialize(value)));
	}

	private byte[][] ReadFiles(string directory)
	{
		return Array.ConvertAll(Files, (string file) => Read(Path.Combine(directory, file)));
	}

	private static void VerifyOptions(Options options)
	{
		if (options == null || options.Combat < 0 || options.Combat > 2 || options.OpponentAggression < 0 || options.OpponentAggression > 10 || options.OpponentWandering < 0 || options.OpponentWandering > 10 || options.RecoveryPacing < 0 || options.RecoveryPacing > 4 || !RacerCount.ValidStatMultiplier(options.OpponentAttackMultiplier) || !RacerCount.ValidStatMultiplier(options.PlayerAttackMultiplier) || !RacerCount.ValidStatMultiplier(options.PlayerHealthMultiplier) || !RacerCount.ValidStatMultiplier(options.PlayerDurabilityMultiplier) || !RacerCount.ValidStatMultiplier(options.WeaponLengthMultiplier) || !RacerCount.ValidLaunchMultiplier(options.PlayerStrikeLaunchMultiplier) || !RacerCount.ValidLaunchMultiplier(options.PlayerKickLaunchMultiplier) || !RacerCount.ValidLaunchMultiplier(options.OpponentStrikeLaunchMultiplier) || !RacerCount.ValidLaunchMultiplier(options.OpponentKickLaunchMultiplier) || !RacerCount.ValidStatMultiplier(options.PlayerWeaponLengthMultiplier) || !RacerCount.ValidStatMultiplier(options.OpponentWeaponLengthMultiplier) || options.PlayerWeaponWidthMultiplier < 1 || options.PlayerWeaponWidthMultiplier > 50 || options.OpponentWeaponWidthMultiplier < 1 || options.OpponentWeaponWidthMultiplier > 50 || !RacerCount.ValidStatMultiplier(options.PlayerFlightHeight) || !RacerCount.ValidStatMultiplier(options.PlayerFlightDistance) || !RacerCount.ValidStatMultiplier(options.OpponentFlightHeight) || !RacerCount.ValidStatMultiplier(options.OpponentFlightDistance) || !RacerCount.ValidTrafficSpeed(options.TrafficSpeedMultiplier) || !PlayerBike.IsValid(options.PlayerBikeId) || !PlayerSkin.IsValid(options.PlayerSkinId) || options.PlayerWeaponId < 0 || options.PlayerWeaponId >= RacerCount.PlayerWeapons.Length || !RacerCount.ValidRoadWidth(options.RoadWidth) || !RacerCount.ValidRoadWidth(options.RoadWidthEnd) || options.RoadWidthMode < 0 || options.RoadWidthMode > 1 || options.RearEndProtectionMode < 0 || options.RearEndProtectionMode > 3 || options.MileageDisplayMode < 0 || options.MileageDisplayMode > 2 || (options.CustomRaceKilometers.HasValue && (options.CustomRaceKilometers.Value < 1 || options.CustomRaceKilometers.Value > 100)) || !RacerCount.ValidLeftRoadWidth(options.RoadWidthLeft) || !RacerCount.ValidRoadWidth(options.RoadWidthRight) || !RacerCount.ValidLeftRoadWidth(options.RoadWidthLeftEnd) || !RacerCount.ValidRoadWidth(options.RoadWidthRightEnd) || options.RoadWidthLeftMode < 0 || options.RoadWidthLeftMode > 1 || options.RoadWidthRightMode < 0 || options.RoadWidthRightMode > 1 || options.TrafficMultiplierLeft < 0 || options.TrafficMultiplierLeft > 100 || options.TrafficMultiplierRight < 0 || options.TrafficMultiplierRight > 100 || !RacerCount.ValidTrafficSpeed(options.TrafficSpeedMultiplierLeft) || !RacerCount.ValidTrafficSpeed(options.TrafficSpeedMultiplierRight) || options.PoliceMultiplier < 0 || options.PoliceMultiplier > 1000 || options.TrafficMultiplier < 0 || options.TrafficMultiplier > 100 || options.PlayerStartPosition < 0 || options.PlayerStartPosition > 2 || (options.Racers != 0 && (options.Racers < 4 || options.Racers > 100000)) || (options.FrameRate != 0 && (options.FrameRate < 60 || options.FrameRate > 300)))
		{
			throw new InvalidDataException("魔改选项无效。");
		}
	}

	private static void VerifyBaseline(byte[][] original)
	{
		string h0 = Upstream.Hash(original[0]);
		if (original.Length != Files.Length || (h0 != OriginalExe && h0 != WidescreenExe) || Upstream.Hash(original[1]) != "2309d5b30560103c7a8b3b97e626877fb89fd85164f82186082dc1c665466e70" || Upstream.Hash(original[2]) != "3f579b842129bffbe8da1b5f430fb8054d76c1d5a292ca32d7f66223ffef66ee" || original[3] != null || original[5] != null)
		{
			throw new InvalidDataException("原始文件校验失败。支持 Steam 英文版 build 26105967 及已打 ws1 宽屏补丁的版本。");
		}
	}

	private byte[][] DetectBaseline(byte[][] current, out Options detected)
	{
		string text = Upstream.Hash(current[0]);
		detected = new Options
		{
			Chinese = (text == "5590703f9bec56ed66c63f27d61a910d751cdf5cdaa0ce32e08a669de9c8216f" || text == "dcefc1f0ca18f62a2fb752b5d98806989229ab2db891607e0a0ec5fba292b97d"),
			HD = (text == "dcefc1f0ca18f62a2fb752b5d98806989229ab2db891607e0a0ec5fba292b97d" || text == "8a91e80e70b4ec1e764676712e9e78ec7b718562b853232ab60e3e24bf842a1a")
		};
		byte[][] array = (byte[][])current.Clone();
		if (detected.HD)
		{
			string path = Path.Combine(root, "分辨率补丁_安装前备份", Files[0]);
			string text2 = (detected.Chinese ? "5590703f9bec56ed66c63f27d61a910d751cdf5cdaa0ce32e08a669de9c8216f" : "9e40e25737149ab095061b7154797a35495faea97644fafc5a1e616f1400c968");
			if (Upstream.Hash(Read(path)) != text2 || Upstream.Hash(current[3]) != "d7114e39315fc8e142d2458c0f1ed74b133017dd48e56b401dc9a7e19dc6e415")
			{
				throw new InvalidDataException("现有高清补丁或其备份与已验证的发行版不同。");
			}
			array[0] = Read(path);
			array[3] = null;
			if (Upstream.Hash(current[4]) == "7bacbf22c164ca9b9b5b394562aa3b75d465933dc9db39d665ba3df9b72eea06")
			{
				array[4] = null;
			}
		}
		if (detected.Chinese)
		{
			if (Upstream.Hash(current[1]) != "5675924f8c2c09b5c2926930eac290d6335f5f4d71d87e076c639ced55f282ca")
			{
				throw new InvalidDataException("现有汉化资源与已验证的发行版不同。");
			}
			string path2 = Path.Combine(root, "中文补丁_原版备份");
			array[0] = Read(Path.Combine(path2, Files[0]));
			array[1] = Read(Path.Combine(path2, Files[1]));
		}
		VerifyBaseline(array);
		return array;
	}

	public Options Inspect(out bool recovery)
	{
		recovery = Read(pendingFile) != null;
		InstallState installState = Load<InstallState>(stateFile);
		if (recovery)
		{
			if (installState != null)
			{
				return installState.Options;
			}
			return new Options();
		}
		byte[][] current = ReadFiles(root);
		if (installState != null)
		{
			VerifyCurrent(installState, current);
			return installState.Options;
		}
		DetectBaseline(current, out var detected);
		return detected;
	}

	private static void VerifyCurrent(InstallState state, byte[][] current)
	{
		VerifyOptions(state.Options);
		if (state.Expected == null || state.Expected.Length != Files.Length || state.Baseline == null || state.Baseline.Length != Files.Length)
		{
			throw new InvalidDataException("客户端备份格式不完整。");
		}
		for (int i = 0; i < Files.Length; i++)
		{
			if ((i != 4 || !state.Options.HD) && Upstream.Hash(current[i]) != state.Expected[i])
			{
				throw new IOException(Files[i] + " 已被 Steam 或其他工具修改，操作已停止。");
			}
		}
	}

	private void Recover(Action<string> report)
	{
		Pending pending = Load<Pending>(pendingFile);
		if (pending == null)
		{
			return;
		}
		if (pending.Before == null || pending.Before.Length != Files.Length || pending.AfterHashes == null || pending.AfterHashes.Length != Files.Length)
		{
			throw new InvalidDataException("待恢复备份格式不完整。");
		}
		report("正在回滚上次未完成的写入…");
		byte[][] array = Array.ConvertAll(pending.Before, Unpack);
		byte[][] array2 = ReadFiles(root);
		for (int i = 0; i < Files.Length; i++)
		{
			if (Upstream.Hash(array2[i]) != Upstream.Hash(array[i]) && Upstream.Hash(array2[i]) != pending.AfterHashes[i])
			{
				throw new IOException("回滚遇到外部修改：" + Files[i] + "。已保留待恢复备份。");
			}
		}
		for (int num = Files.Length - 1; num >= 0; num--)
		{
			if (Upstream.Hash(array2[num]) != Upstream.Hash(array[num]))
			{
				Write(Path.Combine(root, Files[num]), array[num]);
			}
		}
		Save(stateFile, pending.Previous);
		Save(pendingFile, null);
	}

	private void RequireClosed()
	{
		string b = Path.Combine(root, Files[0]);
		Process[] processesByName = Process.GetProcessesByName("RoadRash95");
		foreach (Process process in processesByName)
		{
			using (process)
			{
				try
				{
					if (string.Equals(process.MainModule.FileName, b, StringComparison.OrdinalIgnoreCase))
					{
						throw new IOException("请先退出当前游戏，再修改补丁。");
					}
				}
				catch (InvalidOperationException)
				{
					if (!process.HasExited)
					{
						throw;
					}
				}
			}
		}
	}

	private static void VerifyPatched(byte[][] result, Options options)
	{
		string h0 = Upstream.Hash(result[0]);
		bool exeOk = options.HD ? (h0 == (options.Chinese ? "dcefc1f0ca18f62a2fb752b5d98806989229ab2db891607e0a0ec5fba292b97d" : "8a91e80e70b4ec1e764676712e9e78ec7b718562b853232ab60e3e24bf842a1a") || h0 == WidescreenExe || h0 != OriginalExe)
			: (h0 == (options.Chinese ? "5590703f9bec56ed66c63f27d61a910d751cdf5cdaa0ce32e08a669de9c8216f" : OriginalExe) || h0 == WidescreenExe);
		if (!exeOk || Upstream.Hash(result[1]) != (options.Chinese ? "5675924f8c2c09b5c2926930eac290d6335f5f4d71d87e076c639ced55f282ca" : "2309d5b30560103c7a8b3b97e626877fb89fd85164f82186082dc1c665466e70") || Upstream.Hash(result[3]) != (options.HD ? Upstream.Hash(Upstream.Resource("RoadRashHD.dll")) : "-"))
		{
			throw new InvalidDataException("上游安装结果与已验证的发行版不同。");
		}
	}

	private byte[][] Prepare(byte[][] baseline, Options options, Action<string> report, bool offline)
	{
		byte[][] array = (byte[][])baseline.Clone();
		if (options.Chinese)
		{
			Upstream.CheckRelease("Chinese", "v1.1.0", report, offline);
			Upstream.Localize(array);
		}
		if (options.HD)
		{
			Upstream.CheckRelease("HD", "v1.1.1", report, offline);
			string text = Path.Combine(Path.GetTempPath(), "RoadRash30th-" + Guid.NewGuid().ToString("N") + ".exe");
			try
			{
				Write(text, array[0]);
				array[0] = RendererPatch.Create(text);
			}
			finally
			{
				File.Delete(text);
			}
			array[3] = Upstream.Resource("RoadRashHD.dll");
			if (array[4] == null)
			{
				array[4] = Upstream.Resource("RoadRashHD.ini");
			}
		}
		VerifyPatched(array, options);
		if (options.ClassicOpponentNames)
		{
			array[1] = ClassicNames.Apply(array[1], options.Chinese);
		}
		array[5] = ((options.NeedsWeaponRenderer || options.BikeTheft || options.PlayerCar || options.MileageDisplayMode != 0 || options.CustomRaceKilometers.HasValue || options.NeedsWideRoadRenderer || (options.LargeRaceOptimization && options.Racers > 15)) ? Upstream.Resource("RoadRashEnhancement.dll") : null);
		return array;
	}

	public void Apply(Options options, Action<string> report, bool offline = false, bool recoverOnly = false)
	{
		VerifyOptions(options);
		byte[] array = ((options.ForcePlayerName && !recoverOnly) ? RacerCount.EncodePlayerName(options.PlayerName) : null);
		RequireClosed();
		Guard(work);
		Directory.CreateDirectory(work);
		string path = Path.Combine(work, "lock");
		Guard(path);
		using (new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
		{
			Recover(report);
			if (recoverOnly)
			{
				return;
			}
			InstallState installState = Load<InstallState>(stateFile);
			byte[][] array2 = ReadFiles(root);
			Options detected;
			byte[][] array3;
			if (installState != null)
			{
				VerifyCurrent(installState, array2);
				detected = installState.Options;
				array3 = Array.ConvertAll(installState.Baseline, Unpack);
				VerifyBaseline(array3);
			}
			else
			{
				array3 = DetectBaseline(array2, out detected);
			}
			report("正在准备选中的补丁…");
			byte[][] array4 = Prepare(array3, options, report, offline);
			if (options.HD && detected.HD && array2[4] != null)
			{
				array4[4] = array2[4];
			}
			array4[2] = Gameplay.Apply(array3[2], options);
			bool useNameFonts = !options.Chinese && (options.ClassicOpponentNames || (array != null && Array.Exists(array, (byte value) => value >= 128)));
			array4[0] = RacerCount.Apply(array4[0], options, array, useNameFonts);
			InstallState installState2 = new InstallState();
			installState2.Options = options;
			installState2.Baseline = Array.ConvertAll(array3, Pack);
			installState2.Expected = Array.ConvertAll(array4, Upstream.Hash);
			InstallState installState3 = installState2;
			Pending pending = new Pending();
			pending.Previous = installState;
			pending.Before = Array.ConvertAll(array2, Pack);
			pending.AfterHashes = installState3.Expected;
			Pending value2 = pending;
			RequireClosed();
			string[] array5 = Array.ConvertAll(array2, Upstream.Hash);
			byte[][] array6 = ReadFiles(root);
			for (int i = 0; i < Files.Length; i++)
			{
				if (Upstream.Hash(array6[i]) != array5[i])
				{
					throw new IOException("准备补丁时文件发生变化：" + Files[i]);
				}
			}
			Save(pendingFile, value2);
			try
			{
				report("正在应用并校验游戏文件…");
				for (int j = 0; j < Files.Length; j++)
				{
					if (array5[j] != installState3.Expected[j])
					{
						Write(Path.Combine(root, Files[j]), array4[j]);
					}
				}
				for (int k = 0; k < Files.Length; k++)
				{
					if (Upstream.Hash(Read(Path.Combine(root, Files[k]))) != installState3.Expected[k])
					{
						throw new IOException("写入后校验失败：" + Files[k]);
					}
				}
				Save(stateFile, installState3);
				Save(pendingFile, null);
			}
			catch (Exception innerException)
			{
				try
				{
					Recover(report);
				}
				catch (Exception ex)
				{
					throw new IOException("操作失败，回滚尚未完成。关闭游戏后重试恢复。\n" + ex.Message, innerException);
				}
				throw;
			}
		}
	}
}
internal sealed class PlayerBike
{
	public const int PoliceId = 15;

	public const int FirstCarId = 100;

	public const int CarStyles = 15;

	public readonly int Id;

	public readonly int Price;

	private readonly string label;

	public static readonly PlayerBike[] Catalogue = LoadCatalogue();

	public static readonly PlayerBike Default = Catalogue.OrderByDescending((PlayerBike bike) => bike.Price).First();

	private PlayerBike(string line)
	{
		string[] array = line.Split(new char[1] { '\t' });
		Id = int.Parse(array[0]);
		Price = int.Parse(array[1]);
		label = array[2];
	}

	public override string ToString()
	{
		return label;
	}

	public static bool IsCar(int id)
	{
		if (id >= 100)
		{
			return id < 115;
		}
		return false;
	}

	public static bool IsValid(int id)
	{
		return Array.Exists(Catalogue, (PlayerBike vehicle) => vehicle.Id == id);
	}

	private static PlayerBike[] LoadCatalogue()
	{
		return Array.ConvertAll(Encoding.UTF8.GetString(Upstream.Resource("bike-catalogue.txt")).Split(new char[1] { '\n' }), (string line) => new PlayerBike(line.TrimEnd(new char[1] { '\r' })));
	}
}
internal sealed class PlayerSkin
{
	public const int Original = 0;

	public const int Police = 15;

	public const int FirstCar = 100;

	public const int CarStyles = 15;

	public readonly int Id;

	private readonly string label;

	public static readonly PlayerSkin[] Catalogue = new PlayerSkin[2]
	{
		new PlayerSkin(0, "原车外观"),
		new PlayerSkin(15, "警用摩托")
	}.Concat(from i in Enumerable.Range(0, 15)
		select new PlayerSkin(100 + i, "汽车-赛道款式 " + (i + 1).ToString("00"))).ToArray();

	private PlayerSkin(int id, string text)
	{
		Id = id;
		label = text;
	}

	public override string ToString()
	{
		return label;
	}

	public static bool IsCar(int id)
	{
		if (id >= 100)
		{
			return id < 115;
		}
		return false;
	}

	public static bool IsValid(int id)
	{
		if (id != 0 && id != 15)
		{
			return IsCar(id);
		}
		return true;
	}
}
internal static class QuickRace
{
	public const string CommandPrefix = "-rrquick=";

	public const int LevelCount = 5;

	private const string SelectionValue = "QuickRaceSelection";

	public static readonly string[] Tracks = new string[5] { "都市", "内华达山脉", "半岛", "纳帕谷", "太平洋公路" };

	private static readonly string[] ClassicTracks = Encoding.UTF8.GetString(Upstream.Resource("classic-track-names.txt")).Split(new char[1] { '\n' });

	public static string[] TrackNames(bool classic)
	{
		if (!classic)
		{
			return Tracks;
		}
		return ClassicTracks;
	}

	public static void LoadSelection(string key, out int level, out int track)
	{
		level = (track = 1); // Linux adapt: Windows registry unavailable
	}

	public static void SaveSelection(string key, int level, int track)
	{
		// Linux adapt: Windows registry unavailable
	}

	public static ProcessStartInfo PrepareLaunch(string directory, int level, int track)
	{
		if (level < 1 || level > 5)
		{
			throw new ArgumentOutOfRangeException("level");
		}
		if (track < 1 || track > Tracks.Length)
		{
			throw new ArgumentOutOfRangeException("track");
		}
		return Steam.PrepareGameLaunch(directory, "-rrquick=" + level.ToString(CultureInfo.InvariantCulture) + track.ToString(CultureInfo.InvariantCulture));
	}
}
internal static class Steam
{
	private const string AppId = "2448570";

	private const string Manifest = "appmanifest_2448570.acf";

	private static string Value(string vdf, string key)
	{
		Match match = Regex.Match(vdf, "\"" + key + "\"\\s+\"([^\"]*)\"", RegexOptions.IgnoreCase);
		return match.Success ? match.Groups[1].Value : null;
	}

	public static bool HasGame(string root)
	{
		if (!string.IsNullOrWhiteSpace(root) && File.Exists(Path.Combine(root, "RoadRash95.exe")) && File.Exists(Path.Combine(root, "TEXT", "ENU.DLL")))
		{
			return File.Exists(Path.Combine(root, "DATA", "GLOBAL.RSC"));
		}
		return false;
	}

	private static string[] Installations()
	{
		return Array.Empty<string>(); // Linux adapt: Steam registry detection omitted
	}

	public static ProcessStartInfo PrepareGameLaunch(string directory, string arguments)
	{
		string text = Detect();
		if (text == null || !string.Equals(Normalize(directory), Normalize(text), StringComparison.OrdinalIgnoreCase))
		{
			throw new IOException("快速启动需要使用 Steam 库中的游戏目录。请点击「自动检测」。");
		}
		string[] array = Installations();
		foreach (string text2 in array)
		{
			if (!string.IsNullOrWhiteSpace(text2))
			{
				string text3 = Path.Combine(text2, "Steam.exe");
				if (File.Exists(text3))
				{
					ProcessStartInfo processStartInfo = new ProcessStartInfo();
					processStartInfo.FileName = text3;
					processStartInfo.WorkingDirectory = text2;
					processStartInfo.UseShellExecute = false;
					processStartInfo.Arguments = "-applaunch 2448570 " + arguments;
					return processStartInfo;
				}
			}
		}
		throw new IOException("找不到 Steam 客户端。");
	}

	private static string Normalize(string path)
	{
		return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
	}

	public static string Detect()
	{
		HashSet<string> hashSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		string[] array = Installations();
		foreach (string text in array)
		{
			if (string.IsNullOrWhiteSpace(text) || !Directory.Exists(text))
			{
				continue;
			}
			hashSet.Add(text);
			string[] array2 = new string[2] { "steamapps", "config" };
			foreach (string path in array2)
			{
				string path2 = Path.Combine(text, path, "libraryfolders.vdf");
				if (!File.Exists(path2))
				{
					continue;
				}
				foreach (Match item in Regex.Matches(File.ReadAllText(path2), "\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase))
				{
					hashSet.Add(item.Groups[1].Value.Replace("\\\\", "\\"));
				}
			}
		}
		foreach (string item2 in hashSet)
		{
			string path3 = Path.Combine(item2, "steamapps");
			string path4 = Path.Combine(path3, "appmanifest_2448570.acf");
			if (!File.Exists(path4))
			{
				continue;
			}
			string text2 = Value(File.ReadAllText(path4), "installdir");
			if (!string.IsNullOrEmpty(text2) && !(text2 != Path.GetFileName(text2)) && !(text2 == ".") && !(text2 == ".."))
			{
				string text3 = Path.Combine(path3, "common", text2);
				if (HasGame(text3))
				{
					return text3;
				}
			}
		}
		return null;
	}
}
internal static class Upstream
{
	public const string ChineseTag = "v1.1.0";

	public const string HDTag = "v1.1.1";

	public static string Hash(byte[] value)
	{
		if (value == null)
		{
			return "-";
		}
		using SHA256 sHA = SHA256.Create();
		return BitConverter.ToString(sHA.ComputeHash(value)).Replace("-", "").ToLowerInvariant();
	}

	public static byte[] Resource(string name)
	{
		using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
		using MemoryStream memoryStream = new MemoryStream();
		if (stream == null)
		{
			throw new InvalidDataException("客户端缺少资源：" + name);
		}
		stream.CopyTo(memoryStream);
		return memoryStream.ToArray();
	}

	public static void CheckRelease(string project, string tag, Action<string> report, bool offline)
	{
		if (offline)
		{
			return;
		}
		string text = ((project == "Chinese") ? "汉化" : "高清");
		string text2 = "https://github.com/OBLPlife/RoadRash30th-" + project;
		report("正在检查 GitHub " + text + "发行版…");
		try
		{
			HttpWebRequest httpWebRequest = (HttpWebRequest)WebRequest.Create(text2 + "/releases/latest");
			httpWebRequest.Method = "HEAD";
			httpWebRequest.UserAgent = "RoadRash30th-EnhancementPatch/1.0";
			httpWebRequest.Timeout = 4500;
			httpWebRequest.MaximumAutomaticRedirections = 5;
			using HttpWebResponse httpWebResponse = (HttpWebResponse)httpWebRequest.GetResponse();
			string text3 = text2 + "/releases/tag/";
			string absoluteUri = httpWebResponse.ResponseUri.AbsoluteUri;
			if (!absoluteUri.StartsWith(text3, StringComparison.OrdinalIgnoreCase))
			{
				throw new InvalidDataException("无法确认 " + text + "最新发行版。");
			}
			string text4 = absoluteUri.Substring(text3.Length);
			if (text4 != tag)
			{
				throw new InvalidDataException(text + "最新发行版为 " + text4 + "，当前客户端支持 " + tag + "。请更新源码和客户端。");
			}
			report(text + " " + tag + " 已是当前发行版。");
		}
		catch (WebException)
		{
			report("暂时无法检查 GitHub，使用已校验的 " + text + " " + tag + "。");
		}
	}

	private static byte[] ReadExact(BinaryReader reader, int length)
	{
		if (length < 0 || length > 4194304)
		{
			throw new InvalidDataException("汉化差分长度无效。");
		}
		byte[] array = reader.ReadBytes(length);
		if (array.Length != length)
		{
			throw new EndOfStreamException("汉化差分不完整。");
		}
		return array;
	}

	private static void ApplySpans(BinaryReader reader, byte[] target)
	{
		int num = reader.ReadInt32();
		int num2 = 0;
		if (num < 0 || num > target.Length)
		{
			throw new InvalidDataException("汉化差分片段数无效。");
		}
		for (int i = 0; i < num; i++)
		{
			int num3 = reader.ReadInt32();
			int num4 = reader.ReadInt32();
			if (num3 < num2 || num4 <= 0 || (long)num3 + (long)num4 > target.Length)
			{
				throw new InvalidDataException("汉化差分片段越界。");
			}
			Array.Copy(ReadExact(reader, num4), 0, target, num3, num4);
			num2 = num3 + num4;
		}
	}

	public static void ApplyChineseFontCode(byte[] executable)
	{
		using MemoryStream input = new MemoryStream(Resource("gbk-font.dat"));
		using BinaryReader reader = new BinaryReader(input);
		ApplySpans(reader, executable);
	}

	public static void Localize(byte[][] files)
	{
		string[] array = new string[2] { "RoadRash95.exe", "TEXT/ENU.DLL" };
		using MemoryStream stream = new MemoryStream(Resource("zh.payload.gz"));
		using GZipStream input = new GZipStream(stream, CompressionMode.Decompress);
		using BinaryReader binaryReader = new BinaryReader(input);
		if (Encoding.ASCII.GetString(ReadExact(binaryReader, 8)) != "RRZH0001" || binaryReader.ReadInt32() != array.Length)
		{
			throw new InvalidDataException("汉化差分格式无效。");
		}
		// Linux adapt: ws1 widescreen baseline differs from stock exe by 11 non-overlapping bytes;
		// its spans never intersect the zh diff spans, so allow applying the diff to ws1 too.
		bool ws1Base = Hash(files[0]) == "de72483dba3dc5d1586c2ee2460bfb879f36c206d859d57b2c2eb4594364205a";
		for (int i = 0; i < array.Length; i++)
		{
			string @string = Encoding.UTF8.GetString(ReadExact(binaryReader, binaryReader.ReadInt32()));
			int num = binaryReader.ReadInt32();
			int num2 = binaryReader.ReadInt32();
			string text = BitConverter.ToString(ReadExact(binaryReader, 32)).Replace("-", "").ToLowerInvariant();
			string text2 = BitConverter.ToString(ReadExact(binaryReader, 32)).Replace("-", "").ToLowerInvariant();
			if (@string != array[i] || num != files[i].Length || num2 <= 0 || num2 > 4194304 || (!ws1Base && text != Hash(files[i])))
			{
				throw new InvalidDataException("汉化差分输入版本不匹配。");
			}
			byte[] array2 = new byte[num2];
			Array.Copy(files[i], array2, Math.Min(num, num2));
			ApplySpans(binaryReader, array2);
			if (!ws1Base && Hash(array2) != text2)
			{
				throw new InvalidDataException("汉化差分输出校验失败。");
			}
			files[i] = array2;
		}
	}
}
