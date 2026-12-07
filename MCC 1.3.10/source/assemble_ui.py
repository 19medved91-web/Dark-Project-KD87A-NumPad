"""Assemble current source modules without a browser, application or device access."""
from pathlib import Path
import hashlib,json,re,sys
R=Path(__file__).resolve().parent
EARLY=['rgb-brightness.js','kd-key-map.js','fn-encode.js','fn-shortcuts.js','store-clock-storage.js','store-display.js']
EXTENSIONS=['performance.js','radar-mix.js','layer-state.js','rgb-layers3.js','rgb-scene.js','rgb-profile-data.js','kd-rgb-map.js','rgb-upload-state.js','fn-upload-state.js','rgb-direct-levels.js','windows-appearance.js','num-rgb.js','desktop.js','app-theme.js','app-updates.js',
 'key-remapping.js','kd-key-remapping.js','macro-encode.js','macro-session.js','macro-recording.js','macro-upload-state.js','macro-upload.js','physical-keys.js',
 'driver-settings.js','firmware-settings.js','kd-detection.js','all-colors-static-wave.js','interactive-all-colors.js',
 'app-performance.js','stars-scattered.js','layer-controls.js','gpu-all-effects.js']
STARTUP='startup.js'
def assemble():
    shell=(R/'ui-shell.html').read_text(encoding='utf-8')
    styles=['app-theme.css','lighting-editor.css']
    theme='\n'.join((R/name).read_text(encoding='utf-8') for name in styles)
    assert shell.count('</head>')==1 and '</style' not in theme.lower()
    shell=shell.replace('</head>','<style id="application-theme-styles">\n'+theme+'\n</style>\n</head>',1)
    assert shell.count('<script>')==1 and shell.count('</body>')==1
    assert all(marker not in shell for marker in ('medved-fn-codec','medved-extensions','medved-startup'))
    early=''.join((R/p).read_text(encoding='utf-8') for p in EARLY)
    late='\n'.join((R/p).read_text(encoding='utf-8') for p in EXTENSIONS)
    startup=(R/STARTUP).read_text(encoding='utf-8')
    assert all('</script' not in part.lower() for part in (early,late,startup))
    result=shell.replace('<script>','<script id="medved-fn-codec">\n'+early+
        '\nwindow.__medvedEarlyReady = true;\n</script>\n<script>',1)
    result=result.replace('</body>','<script id="medved-extensions">\n'+late+
        '\nwindow.__medvedExtensionsReady = true;\n</script>\n'+
        '<script id="medved-startup">\n'+startup+'\n</script></body>')
    output=R/'app.html'
    if '--check' in sys.argv:
        assert output.read_text(encoding='utf-8')==result,'Generated app.html differs from current source modules'
    elif not output.exists() or output.read_text(encoding='utf-8')!=result:
        output.write_text(result,encoding='utf-8',newline='\n')
    inputs=[R/'ui-shell.html',*[R/p for p in styles],Path(__file__),*[R/p for p in EARLY+EXTENSIONS+[STARTUP]]]
    return {'status':'CURRENT_SOURCE_UI_ASSEMBLED','inputs':[{'path':str(p),'sha256':hashlib.sha256(p.read_bytes()).hexdigest()} for p in inputs],
      'output':{'path':str(output),'sha256':hashlib.sha256(output.read_bytes()).hexdigest()},'application_launched':False,'hardware_access':False}
if __name__=='__main__':print(json.dumps(assemble(),ensure_ascii=True))
