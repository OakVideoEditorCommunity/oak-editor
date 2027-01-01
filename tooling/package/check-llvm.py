"""Fail packaging on missing dependencies, wrong architecture or incomplete ORC exports."""
import ctypes
import pathlib
import platform
import sys

root = pathlib.Path(sys.argv[1]).resolve()
name = {"Linux": "libLLVM-23.so", "Windows": "LLVM-C.dll", "Darwin": "libLLVM-23.dylib"}[platform.system()]
if not (root / "LICENSE.txt").stat().st_size:
    raise SystemExit("Missing LLVM license")
lib = ctypes.CDLL(str(root / name))
version = [ctypes.c_uint() for _ in range(3)]
lib.LLVMGetVersion(*(ctypes.byref(v) for v in version))
if version[0].value != 23:
    raise SystemExit("Expected LLVM 23")
arch = "AArch64" if platform.machine().lower() in ("arm64", "aarch64") else "X86"
for suffix in ("TargetInfo", "Target", "TargetMC", "AsmPrinter"):
    getattr(lib, "LLVMInitialize" + arch + suffix)()
for symbol in """LLVMConsumeError LLVMContextCreate LLVMOrcCreateNewThreadSafeContextFromLLVMContext
LLVMOrcDisposeThreadSafeContext LLVMCreateMemoryBufferWithMemoryRangeCopy LLVMParseIRInContext
LLVMOrcCreateNewThreadSafeModule LLVMOrcLLJITGetMainJITDylib LLVMOrcLLJITAddLLVMIRModule
LLVMOrcLLJITLookup LLVMGetHostCPUFeatures LLVMDisposeMessage LLVMGetBufferStart LLVMGetBufferSize
LLVMOrcLLJITGetObjTransformLayer LLVMOrcObjectTransformLayerSetTransform LLVMOrcLLJITAddObjectFile""".split():
    getattr(lib, symbol)
jit = ctypes.c_void_p()
lib.LLVMOrcCreateLLJIT.restype = lib.LLVMOrcDisposeLLJIT.restype = ctypes.c_void_p
if lib.LLVMOrcCreateLLJIT(ctypes.byref(jit), None) or lib.LLVMOrcDisposeLLJIT(jit):
    raise SystemExit("LLVM ORC initialization failed")
