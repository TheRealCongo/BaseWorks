// ClipWorks' optional AI models, for the question BaseWorks asks before it installs ClipWorks: this PC's hardware, the
// models it can run, and the download of the ones the user ticks into ClipWorks' models folder (%APPDATA%\ClipWorks\models,
// which ClipWorks reads and which updates and uninstalls never touch).
// This copies ClipWorks' src/models.js (keys, file names, sources and the hardware rules): keep the two in step.
// Nothing breaks if they drift: ClipWorks still offers any missing model the first time one of its tools needs it.
using System;
using System.Collections.Generic;
using System.IO;
using System.Management;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

class AiModel {
  public string Key, Name, Tools, Need;
  public double Mb;
  public string[][] Files;   // { file name in the models folder, where it comes from, its SHA-256 }
}

class AiNeed { public string Name; public bool Gpu; public double Ram; }

// What ClipWorks' tools need from the PC: the models on the graphics card need WebGPU from a real graphics card and about
// 8 GB of memory; the rest run on the processor and need about 4 GB. Gpu is "ok", "software" or "none", as ClipWorks' own
// system check says it; RamGB < 0 means it couldn't be read.
class Hardware {
  public string Gpu = "none", Card = "no graphics card found";
  public double RamGB = -1;

  [StructLayout(LayoutKind.Sequential)]
  class MemoryStatusEx { public uint dwLength = 64, dwMemoryLoad; public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual; }
  [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx([In, Out] MemoryStatusEx m);
  [DllImport("d3d12.dll")] static extern int D3D12CreateDevice(IntPtr adapter, int minimumFeatureLevel, ref Guid riid, IntPtr device);

  // ClipWorks asks Chromium for WebGPU, which BaseWorks can't. On Windows WebGPU runs on Direct3D 12, so a real graphics
  // card plus a Direct3D 12 device at feature level 11.0 is the same answer in practice. ClipWorks checks again when it runs.
  public static Hardware Check() {
    var hw = new Hardware();
    try { var m = new MemoryStatusEx(); if (GlobalMemoryStatusEx(m)) hw.RamGB = Math.Round(m.ullTotalPhys / 1073741824.0, 1); } catch (Exception) { }
    bool real = false;
    try {
      using (var s = new ManagementObjectSearcher("SELECT Name FROM Win32_VideoController"))
        foreach (ManagementObject o in s.Get()) using (o) {
          string n = ((o["Name"] as string) ?? "").Trim();
          if (n.Length == 0 || n.StartsWith("Microsoft Basic", StringComparison.OrdinalIgnoreCase) || n.StartsWith("Microsoft Remote", StringComparison.OrdinalIgnoreCase)) continue;
          if (!real) { hw.Card = n; real = true; }
        }
    } catch (Exception) { }
    bool d3d12 = false;
    try { var iid = new Guid("189819f1-1db6-4b57-be54-1821339b85f7"); d3d12 = D3D12CreateDevice(IntPtr.Zero, 0xb000, ref iid, IntPtr.Zero) >= 0; }   // S_FALSE: it could be made
    catch (Exception) { }
    hw.Gpu = !real ? "software" : d3d12 ? "ok" : "none";
    return hw;
  }

  public string Summary() {
    string gpu = Gpu == "ok" ? "WebGPU ready" : Gpu == "software" ? "software graphics only" : "no WebGPU";
    return Card + " · " + gpu + (RamGB >= 0 ? " · " + RamGB.ToString("0.#") + " GB memory" : "");
  }
}

static class StudioModels {
  const string HF = "https://huggingface.co/";

  public static readonly Dictionary<string, AiNeed> Needs = new Dictionary<string, AiNeed> {
    { "transcribe", new AiNeed { Name = "Transcription", Ram = 4 } }, { "faces", new AiNeed { Name = "Smart Reframe and Face Refinement", Ram = 4 } },
    { "people", new AiNeed { Name = "Facial recognition", Ram = 4 } }, { "tts", new AiNeed { Name = "Text to speech", Ram = 4 } },
    { "search", new AiNeed { Name = "Object search", Gpu = true, Ram = 8 } }, { "mask", new AiNeed { Name = "Magic Mask", Gpu = true, Ram = 8 } },
    { "depth", new AiNeed { Name = "Depth Map", Gpu = true, Ram = 8 } }, { "remix", new AiNeed { Name = "Music Remixer", Gpu = true, Ram = 8 } },
    { "scale", new AiNeed { Name = "Super Scale", Gpu = true, Ram = 8 } }, { "clone", new AiNeed { Name = "Text to speech with Chatterbox", Gpu = true, Ram = 8 } },
  };

  // Each file's SHA-256 is pinned (the sources are public repositories whose files can change, and the speech engine is a
  // program): a download that doesn't match is thrown away. Updating a model means updating its hash here and in ClipWorks'
  // src/models.js.
  static string[] F(string file, string url, string sha256) { return new[] { file, url, sha256 }; }

  public static readonly AiModel[] All = {
    new AiModel { Key = "whisper", Name = "Speech recognition", Tools = "Transcription, subtitles from audio, text-based editing", Need = "transcribe", Mb = 574,
      Files = new[] { F("ggml-large-v3-turbo-q5_0.bin", HF + "ggerganov/whisper.cpp/resolve/main/ggml-large-v3-turbo-q5_0.bin", "394221709cd5ad1f40c46e6031ca61bce88931e6e088c188294c6d5a55ffa7e2") } },
    new AiModel { Key = "yunet", Name = "Face detector", Tools = "Smart Reframe, Face Refinement, facial recognition", Need = "faces", Mb = 0.2,
      Files = new[] { F("face_detection_yunet_2023mar.onnx", "https://github.com/opencv/opencv_zoo/raw/main/models/face_detection_yunet/face_detection_yunet_2023mar.onnx", "8f2383e4dd3cfbb4553ea8718107fc0423210dc964f9f4280604804ed2552fa4") } },
    new AiModel { Key = "sface", Name = "Face recognition", Tools = "Facial recognition", Need = "people", Mb = 39,
      Files = new[] { F("face_recognition_sface_2021dec.onnx", "https://github.com/opencv/opencv_zoo/raw/main/models/face_recognition_sface/face_recognition_sface_2021dec.onnx", "0ba9fbfa01b5270c96627c4ef784da859931e02f04419c829e83484087c34e79") } },
    new AiModel { Key = "sam", Name = "Object masks", Tools = "Magic Mask", Need = "mask", Mb = 78,
      Files = new[] { F("sam21t_vision_encoder_fp16.onnx", HF + "onnx-community/sam2.1-hiera-tiny-ONNX/resolve/main/onnx/vision_encoder_fp16.onnx", "7773e79d589dada8e1e630cc7eb18b17b2c5b4faeb1eaab5ebf9df618ecbd50a"),
        F("sam21t_vision_encoder_fp16.onnx_data", HF + "onnx-community/sam2.1-hiera-tiny-ONNX/resolve/main/onnx/vision_encoder_fp16.onnx_data", "a4dd3759e9b6a476d991fb3493787992e78777e51462695e1bede71ae258103e"),
        F("sam21t_prompt_encoder_mask_decoder_fp16.onnx", HF + "onnx-community/sam2.1-hiera-tiny-ONNX/resolve/main/onnx/prompt_encoder_mask_decoder_fp16.onnx", "00ac7200451f246e8307aa1a1648113f47dc45625738406403a0e6b86c69fc55"),
        F("sam21t_prompt_encoder_mask_decoder_fp16.onnx_data", HF + "onnx-community/sam2.1-hiera-tiny-ONNX/resolve/main/onnx/prompt_encoder_mask_decoder_fp16.onnx_data", "027b457a53f5bd76bb401c59555448451d04b4eab6d2f6a6758406b40133ee2c") } },
    new AiModel { Key = "depth", Name = "Depth", Tools = "Depth Map", Need = "depth", Mb = 50,
      Files = new[] { F("depth_anything_v2_small_fp16.onnx", HF + "onnx-community/depth-anything-v2-small/resolve/main/onnx/model_fp16.onnx", "2df6223f206b5164e21f664ace61dabeb9bb6a49b8b5a3e00510b4807d0f5b04") } },
    new AiModel { Key = "demucs", Name = "Music separation", Tools = "Music Remixer", Need = "remix", Mb = 166,
      Files = new[] { F("htdemucs_fp16weights.onnx", HF + "adowu/htdemucs-onnx/resolve/main/htdemucs_fp16weights.onnx", "d05c269d0178d2a72ad484b10b11dd370193fc923201c3b27a99f848745db70a") } },
    new AiModel { Key = "esrgan", Name = "Upscaler", Tools = "Super Scale", Need = "scale", Mb = 5,
      Files = new[] { F("realesrgan_x4.onnx", HF + "TheGuy444/Real-ESRGAN-ONNX/resolve/main/onnx/model.onnx", "2d1810f8b75c6a899487decf933697241eafbe6327d7b723674ba6df73a08fda"),
        F("realesrgan_x4.data", HF + "TheGuy444/Real-ESRGAN-ONNX/resolve/main/onnx/model.data", "512d0ec9940c2e9d85d27f2952f12a0b77b7841dc22df4ce9f3ea458bc98f37f") } },
    new AiModel { Key = "clip", Name = "Picture search", Tools = "Object search", Need = "search", Mb = 305,
      Files = new[] { F("clip_b32_vision_fp16.onnx", HF + "Xenova/clip-vit-base-patch32/resolve/main/onnx/vision_model_fp16.onnx", "35c4e0fb0aeee527dcde1693520b214a34424a786babd530f35366bad5844efd"),
        F("clip_b32_text_fp16.onnx", HF + "Xenova/clip-vit-base-patch32/resolve/main/onnx/text_model_fp16.onnx", "df587ffbf248bf20d44fa6e16adc5ebc27ead691860e5333dbdaab5fd6bf3f6e"),
        F("clip_b32_tokenizer.json", HF + "Xenova/clip-vit-base-patch32/resolve/main/tokenizer.json", "f7f3b7af117d467b58374797691a6438d3e6b9e9cef800dfd5dced7f697a90cd") } },
    new AiModel { Key = "tts", Name = "Speech engine and voice", Tools = "Text to speech", Need = "tts", Mb = 101,
      Files = new[] { F("piper_windows_amd64.zip", "https://github.com/rhasspy/piper/releases/download/2023.11.14-2/piper_windows_amd64.zip", "f3c58906402b24f3a96d92145f58acba6d86c9b5db896d207f78dc80811efcea"),
        F("en_US-libritts_r-medium.onnx", HF + "rhasspy/piper-voices/resolve/main/en/en_US/libritts_r/medium/en_US-libritts_r-medium.onnx", "10bb85e071d616fcf4071f369f1799d0491492ab3c5d552ec19fb548fac13195"),
        F("en_US-libritts_r-medium.onnx.json", HF + "rhasspy/piper-voices/resolve/main/en/en_US/libritts_r/medium/en_US-libritts_r-medium.onnx.json", "b471dc60d2d8335e819c393d196d6fbf792817f40051257b269878505bc9afb3") } },
    new AiModel { Key = "chatterbox", Name = "Voice from a clip", Tools = "Text to speech with Chatterbox", Need = "clone", Mb = 1445,
      Files = new[] { F("cbt_language_model_q4f16.onnx", HF + "ResembleAI/chatterbox-turbo-ONNX/resolve/main/onnx/language_model_q4f16.onnx", "4c5d83674c52bb71683a1ea1f60e2608b80cda48aafce67e8f8c03162c474ad5"),
        F("cbt_language_model_q4f16.onnx_data", HF + "ResembleAI/chatterbox-turbo-ONNX/resolve/main/onnx/language_model_q4f16.onnx_data", "f084f21f977e365e76e622d2958c309ff894537f7b7133ac7fc5ce8fc055d6f9"),
        F("cbt_embed_tokens_q4f16.onnx", HF + "ResembleAI/chatterbox-turbo-ONNX/resolve/main/onnx/embed_tokens_q4f16.onnx", "e5c9507c89e770e35d68bdd669e4ae44b34272232e84f010f2c97959feae79b3"),
        F("cbt_embed_tokens_q4f16.onnx_data", HF + "ResembleAI/chatterbox-turbo-ONNX/resolve/main/onnx/embed_tokens_q4f16.onnx_data", "37e96447b5f3ef46f46fb35cc599cfcb95b277e5528cc0c89bab78169da620ef"),
        F("cbt_speech_encoder_fp16.onnx", HF + "ResembleAI/chatterbox-turbo-ONNX/resolve/main/onnx/speech_encoder_fp16.onnx", "5544f87c3e1615a31f5dc3ccdf9ba52a9f5fb8f6018e72796235fc1cfd5ebc9f"),
        F("cbt_speech_encoder_fp16.onnx_data", HF + "ResembleAI/chatterbox-turbo-ONNX/resolve/main/onnx/speech_encoder_fp16.onnx_data", "d24b817ff61489373ab13033cbdc28a5ba8347341248a00f9a63f10888e81d73"),
        F("cbt_conditional_decoder.onnx", HF + "ResembleAI/chatterbox-turbo-ONNX/resolve/main/onnx/conditional_decoder.onnx", "8c43f3a1d0ddb1a86e226a244d7cda5396c67f5c6412789c23900c646e3ffc50"),
        F("cbt_conditional_decoder.onnx_data", HF + "ResembleAI/chatterbox-turbo-ONNX/resolve/main/onnx/conditional_decoder.onnx_data", "05f162a519f3e9abaf0b7337ae037f4af8b2b30c4455d39b2c61ed3a9b2b5476"),
        F("cbt_tokenizer.json", HF + "ResembleAI/chatterbox-turbo-ONNX/resolve/main/tokenizer.json", "3f04e34bea22f9144d1a19151154095bc9ce0430bf421304f5797e716288a906") } },
  };

  // Why this PC can't run the model's tool, in a few plain words; "" when it can. Memory counts as enough at three
  // quarters of the figure, as in ClipWorks (Windows reports less than is fitted when the graphics chip borrows some).
  public static string WhyNot(AiModel m, Hardware hw) {
    var n = Needs[m.Need];
    if (n.Gpu && hw.Gpu == "software") return "it needs a real graphics card, and this one has software graphics only.";
    if (n.Gpu && hw.Gpu != "ok") return "it needs a graphics card with WebGPU support.";
    if (hw.RamGB >= 0 && hw.RamGB < n.Ram * 0.75) return "it needs about " + n.Ram + " GB of memory, and this one has " + hw.RamGB.ToString("0.#") + " GB.";
    return "";
  }

  public static bool Here(AiModel m, string dir) {
    foreach (var f in m.Files) if (!File.Exists(Path.Combine(dir, f[0]))) return false;
    return true;
  }

  // Downloads each missing file of the chosen models into dir, kept as .part until whole, as ClipWorks does. With verify, a file
  // must match its pinned SHA-256 or it is thrown away (a test copy's local stand-ins are downloaded without). A model whose
  // download fails or doesn't match is left out (ClipWorks offers it again when its tool needs it); returns the names of those,
  // a mismatch saying so after the name. progress(label, got, total) is per file. Cancelling stops at once and leaves no
  // part file.
  public const string Changed = " (the file online isn't the one expected: its checksum differs)";

  public static List<string> Download(IList<AiModel> models, string dir, Func<string, string, string> source, bool verify, string agent,
                                      Action<string, long, long> progress, Func<bool> cancelled) {
    Directory.CreateDirectory(dir);
    var todo = new List<KeyValuePair<AiModel, string[]>>();
    foreach (var m in models) foreach (var f in m.Files) if (!File.Exists(Path.Combine(dir, f[0]))) todo.Add(new KeyValuePair<AiModel, string[]>(m, f));
    var failed = new List<string>();
    for (int i = 0; i < todo.Count; i++) {
      var m = todo[i].Key; var f = todo[i].Value;
      if (failed.Exists(delegate(string n) { return n == m.Name || n == m.Name + Changed; })) continue;
      string dest = Path.Combine(dir, f[0]), part = dest + ".part", label = m.Name + " (" + (i + 1) + " of " + todo.Count + ")";
      bool mismatch = false;
      try {
        var req = (HttpWebRequest)WebRequest.Create(source(f[1], f[0]));
        req.UserAgent = agent; req.AllowAutoRedirect = true; req.Timeout = 30000; req.ReadWriteTimeout = 60000;
        using (var res = (HttpWebResponse)req.GetResponse())
        using (var src = res.GetResponseStream())
        using (var sha = SHA256.Create()) {
          long total = res.ContentLength, got = 0, last = 0;
          using (var dst = File.Create(part)) {
            var buf = new byte[1 << 16]; int n;
            while ((n = src.Read(buf, 0, buf.Length)) > 0) {
              if (cancelled()) throw new OperationCanceledException();
              dst.Write(buf, 0, n); sha.TransformBlock(buf, 0, n, null, 0); got += n;
              if (got - last >= (1 << 18)) { last = got; progress(label, got, total); }
            }
          }
          sha.TransformFinalBlock(new byte[0], 0, 0);
          if (total > 0 && got != total) throw new IOException("the download stopped early");
          if (verify && Sha.Hex(sha.Hash) != f[2]) { mismatch = true; throw new IOException("the file isn't the one expected"); }
          progress(label, got, got);
        }
        if (File.Exists(dest)) File.Delete(dest);
        File.Move(part, dest);
      } catch (OperationCanceledException) {
        try { File.Delete(part); } catch (Exception) { }
        throw;
      } catch (Exception) {
        try { File.Delete(part); } catch (Exception) { }
        failed.Add(m.Name + (mismatch ? Changed : ""));
      }
    }
    return failed;
  }
}
