"""Static checks for the transfer engine (no Windows needed): the pooled buffers, bounded queues and wake-up signal stay in place, and the wire format is untouched."""
import pathlib, unittest

SRC = pathlib.Path(__file__).resolve().parent.parent / "src"


def text(*parts):
    return (SRC.joinpath(*parts)).read_text(encoding="utf-8-sig")


class TransferPerfTests(unittest.TestCase):
    def test_parallel_chunks_uses_pool_and_bounded_queues(self):
        t = text("Transfer", "ParallelChunks.cs")
        self.assertNotIn("Channel.CreateUnbounded", t)
        self.assertNotIn("Task.Delay(200, pt)", t)   # parked workers wake by signal, not by polling
        self.assertIn("StreamsChanged", t)
        self.assertIn("Return(buf); pool.Return(hdr)", t)   # RunStream buffers go back to the pool
        self.assertNotIn("new byte[Cs]", t)
        self.assertNotIn("new byte[20 + N + N * 32]", t)   # the map image is built once per session
        self.assertIn("File.Move(tmp, map, true)", t)   # atomic map save is kept
        self.assertIn("CryptographicOperations.FixedTimeEquals", t)
        self.assertIn("UiMs", t)   # progress to the window follows the tuning

    def test_adaptive_has_no_per_evaluation_allocations(self):
        t = text("Transfer", "Adaptive.cs")
        self.assertNotIn("if (hi > ceiling) { }", t)
        self.assertNotIn("AllocHGlobal", t)
        self.assertNotIn("new double[n]", t)
        self.assertIn("stackalloc double[Window]", t)
        self.assertIn("class WakeSignal", t)

    def test_secure_stream_wire_format_and_cleanup(self):
        t = text("Network", "Secure.cs")
        self.assertIn("{ 0x4D, 0x49, 0x45, 0x31 }", t)   # "MIE1"
        self.assertIn("const int MaxPlain = 64 * 1024", t)   # a bigger record would break older peers
        self.assertIn("Nonce(nonce, sendCtr++)", t)   # one nonce per record, never reused
        self.assertIn("writeLock.Dispose()", t)
        self.assertIn("clearArray: true", t)   # the plaintext buffer is wiped before it goes back to the pool


if __name__ == "__main__":
    unittest.main()
