"""Print the interface of the shipped RealESRGANx2.mlpackage (input/output types, scaling) so converted models can copy it."""
import sys, coremltools as ct
p = sys.argv[1] if len(sys.argv) > 1 else "~/Library/Application Support/Emberlight/Models/RealESRGANx2.mlpackage"
import os
m = ct.models.MLModel(os.path.expanduser(p), compute_units=ct.ComputeUnit.CPU_ONLY)
spec = m.get_spec()
print(spec.description)
print(spec.specificationVersion)
