using System;
using System.IO;
using System.IO.MemoryMappedFiles;

// ⚠️ 本文件同时编译进主程序侧（net8，PF.Vision.VisionMaster）和 worker（net48，PF.VisionMaster.Worker，链接编译），
//    只能用两边都有的 API 与 C# 语法，改完两边都要编译通过。移植自 WinForms 仓库，之后各自维护。
namespace PF.Vision.VisionMaster.Protocol
{
    /// <summary>共享内存帧通道的内存布局常量（写端 / 读端共用）。</summary>
    internal static class SharedFrameLayout
    {
        /// <summary>头部魔数 "PFVF"（PowerFocus Vision Frame），校验两端布局版本一致。</summary>
        public const int Magic = unchecked((int)0x50465646);

        /// <summary>头部 16 字节：magic(4) + slotCount(4) + slotCapacity(8)，之后是连续槽位。</summary>
        public const int HeaderSize = 16;
    }

    /// <summary>
    /// 共享内存帧通道·写端（主程序侧）。图像不跟管道里的 JSON 走：JSON 里的 byte[] 是 Base64（体积 +33%），
    /// 双端编解码动辄数百毫秒；500 万像素彩图 15MB 走本通道只是一次内存拷贝。
    /// <para>生命周期跟随 worker：每次拉起 worker 都用新名字新建（旧 worker 还没完全退出时同名 CreateNew 会失败）。</para>
    /// <para>槽位覆写安全性靠上层不变量：管道协议严格一问一答，任意时刻最多 1 帧在途，2 个槽位足够；
    /// 将来若做流水线预写，槽数必须 ≥ 在途帧数 + 1。</para>
    /// </summary>
    internal sealed class SharedFrameWriter : IDisposable
    {
        private readonly MemoryMappedFile _mmf;
        private readonly MemoryMappedViewAccessor _view;
        private readonly long _slotCapacity;
        private readonly int _slotCount;
        private int _nextSlot;

        /// <param name="name">通道名</param>
        /// <param name="slotCount">槽位个数</param>
        /// <param name="slotCapacity">单个槽位字节数（按最大帧算：宽×高×通道数）</param>
        public SharedFrameWriter(string name, int slotCount, long slotCapacity)
        {
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("通道名不能为空", nameof(name));
            if (slotCount < 1) throw new ArgumentOutOfRangeException(nameof(slotCount), "槽位个数至少为 1");
            if (slotCapacity < 1) throw new ArgumentOutOfRangeException(nameof(slotCapacity), "槽位容量至少为 1 字节");

            _slotCount = slotCount;
            _slotCapacity = slotCapacity;
            long capacity = checked(SharedFrameLayout.HeaderSize + slotCount * slotCapacity);

            // CreateNew：非持久化 MMF（页文件支撑，进程全退出后自动回收），重名抛异常
            _mmf = MemoryMappedFile.CreateNew(name, capacity);
            _view = _mmf.CreateViewAccessor(0, capacity);
            _view.Write(0, SharedFrameLayout.Magic);
            _view.Write(4, slotCount);
            _view.Write(8, slotCapacity);
        }

        /// <summary>写入一帧（槽位轮转）。帧超过槽容量返回 false，调用方回退到管道内联传输。</summary>
        public bool TryWriteFrame(byte[] pixels, out int slotIndex)
        {
            if (pixels == null) throw new ArgumentNullException(nameof(pixels));
            if (pixels.LongLength > _slotCapacity)
            {
                slotIndex = -1;
                return false;
            }

            slotIndex = _nextSlot;
            _nextSlot = (_nextSlot + 1) % _slotCount;
            _view.WriteArray(SharedFrameLayout.HeaderSize + (long)slotIndex * _slotCapacity, pixels, 0, pixels.Length);
            return true;
        }

        public void Dispose()
        {
            _view.Dispose();
            _mmf.Dispose();
        }
    }

    /// <summary>共享内存帧通道·读端（worker 侧）。按名缓存，名字变了就重开。</summary>
    internal sealed class SharedFrameReader : IDisposable
    {
        private readonly MemoryMappedFile _mmf;
        private readonly MemoryMappedViewAccessor _view;
        private readonly long _slotCapacity;
        private readonly int _slotCount;

        public SharedFrameReader(string name)
        {
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("通道名不能为空", nameof(name));

            _mmf = MemoryMappedFile.OpenExisting(name);
            _view = _mmf.CreateViewAccessor(0, 0); // size=0 表示到末尾
            _slotCount = _view.ReadInt32(4);
            _slotCapacity = _view.ReadInt64(8);
            if (_view.ReadInt32(0) != SharedFrameLayout.Magic || _slotCount < 1 || _slotCapacity < 1)
                throw new IOException($"共享内存帧通道「{name}」的头部不合法，两端布局版本可能不一致");
        }

        /// <summary>从指定槽位取回 length 字节（与写端写入量一致）。</summary>
        public byte[] ReadFrame(int slotIndex, int length)
        {
            if (length < 0) throw new ArgumentOutOfRangeException(nameof(length));
            if ((uint)slotIndex >= (uint)_slotCount)
                throw new ArgumentOutOfRangeException(nameof(slotIndex), $"槽位下标 {slotIndex} 超出范围（共 {_slotCount} 个）");
            if (length > _slotCapacity)
                throw new InvalidOperationException($"帧长度 {length} 超过槽容量 {_slotCapacity}，与写端容量配置不一致");

            var buffer = new byte[length];
            _view.ReadArray(SharedFrameLayout.HeaderSize + (long)slotIndex * _slotCapacity, buffer, 0, length);
            return buffer;
        }

        public void Dispose()
        {
            _view.Dispose();
            _mmf.Dispose();
        }
    }
}
