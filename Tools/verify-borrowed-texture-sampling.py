#!/usr/bin/env python3
"""Compile/execute borrowed .cginc scalar math; does not verify GPU compilation."""
import pathlib
import subprocess
import tempfile

ROOT = pathlib.Path(__file__).resolve().parents[1]
COLOR_HEADER = ROOT / "Packages/com.fujisheng.urui/Runtime/Resources/URUI/PremultipliedColor.cginc"
HEADER = ROOT / "Packages/com.fujisheng.urui/Runtime/Resources/URUI/BorrowedTextureSampling.cginc"
FIXTURE = ROOT / "Tools/Tests/BorrowedTextureSampling/borrowed_texture_sampling.cpp"


def main():
    if not HEADER.is_file() or not COLOR_HEADER.is_file():
        raise SystemExit("FAIL: shared borrowed-texture sampling helper is missing")
    with tempfile.TemporaryDirectory(prefix="urui-borrowed-shader-") as directory:
        inc = pathlib.Path(directory)
        (inc / "PremultipliedColor.cginc").write_text(COLOR_HEADER.read_text(), encoding="utf-8")
        sampling_src = HEADER.read_text(encoding="utf-8")
        sampling_src = sampling_src.replace("Texture2D<float4> _MainTex;\n", "Texture2D _MainTex;\n", 1)
        sampling_src = sampling_src.replace("Texture2D<float4> inputTexture", "Texture2D& inputTexture")
        sampling_src = sampling_src.replace("out int ", "int& ").replace("out float ", "float& ")
        (inc / "BorrowedTextureSampling.cginc").write_text(sampling_src, encoding="utf-8")
        binary = inc / "linear"
        subprocess.run(["c++", "-std=c++17", "-Wall", "-Wextra", "-Werror", "-I", str(inc),
                        "-DUSE_ADAPTED_CGINC=1", str(FIXTURE), "-o", str(binary)], check=True)
        subprocess.run([str(binary)], check=True)


if __name__ == "__main__":
    main()
