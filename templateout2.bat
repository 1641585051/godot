
scons platform=windows target=editor module_mono_enabled=yes debug_symbols=yes profiler=tracy profiler_path=D:/GodotTracyExportTemplate/tracy-0.13.1 d3d12=no

scons platform=windows target=template_debug module_mono_enabled=yes debug_symbols=yes profiler=tracy profiler_path=D:/GodotTracyExportTemplate/tracy-0.13.1 d3d12=no
scons platform=windows target=template_release module_mono_enabled=yes debug_symbols=yes profiler=tracy profiler_path=D:/GodotTracyExportTemplate/tracy-0.13.1 d3d12=no


.\bin\godot.windows.editor.x86_64.mono --headless --generate-mono-glue modules\mono\glue

python .\modules\mono\build_scripts\build_assemblies.py --use-tracy-on-cs --push-nupkgs-local=C:\Users\16415\.nuget\packages --godot-output-dir=.\bin --godot-platform=windows