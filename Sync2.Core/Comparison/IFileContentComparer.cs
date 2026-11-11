using System.IO;
using System.Threading;

namespace Sync2.Core.Comparison
{
    /// <summary>Compares the bytes of two files. Abstracted so tests need no real files.</summary>
    public interface IFileContentComparer
    {
        /// <exception cref="IOException">A file could not be read.</exception>
        bool AreEqual(string leftFullPath, string rightFullPath, CancellationToken cancellationToken);
    }

    /// <summary>Streaming byte comparison that stops at the first difference.</summary>
    public sealed class StreamContentComparer : IFileContentComparer
    {
        private const int BufferSize = 81920;

        public bool AreEqual(string leftFullPath, string rightFullPath, CancellationToken cancellationToken)
        {
            byte[] leftBuffer = new byte[BufferSize];
            byte[] rightBuffer = new byte[BufferSize];

            using (FileStream left = Open(leftFullPath))
            using (FileStream right = Open(rightFullPath))
            {
                if (left.Length != right.Length)
                    return false;

                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    int leftCount = ReadFully(left, leftBuffer);
                    int rightCount = ReadFully(right, rightBuffer);

                    if (leftCount != rightCount)
                        return false;
                    if (leftCount == 0)
                        return true;

                    for (int i = 0; i < leftCount; i++)
                    {
                        if (leftBuffer[i] != rightBuffer[i])
                            return false;
                    }
                }
            }
        }

        private static FileStream Open(string path)
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read,
                                  FileShare.ReadWrite | FileShare.Delete, BufferSize, FileOptions.SequentialScan);
        }

        private static int ReadFully(Stream stream, byte[] buffer)
        {
            int total = 0;
            while (total < buffer.Length)
            {
                int read = stream.Read(buffer, total, buffer.Length - total);
                if (read == 0)
                    break;
                total += read;
            }
            return total;
        }
    }
}
