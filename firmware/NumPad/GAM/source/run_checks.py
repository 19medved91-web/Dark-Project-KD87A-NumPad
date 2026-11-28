from pathlib import Path
import json,re,subprocess,sys
R=Path(__file__).resolve().parents[1];B=R/'build';C=Path('C:/msys64/clang64/bin/clang.exe');results={};total=0
for name in (sys.argv[1:] or ('native_checks','ep0_checks','hid_report_checks','journal_checks')):
 exe=B/(name+'.exe');extra=[]
 if name=='hid_report_checks':extra=['-DNUM_HOST_TEST',str(R/'source/firmware/shared/lamp_array.c'),str(R/'source/firmware/numpad/lamp_num.c'),str(R/'source/firmware/numpad/num_identity.c'),str(R/'source/host_uid.c')]
 p=subprocess.run([str(C),'-O2',str(R/'source'/(name+'.c')),*extra,'-o',str(exe)],capture_output=True,text=True)
 if p.returncode:raise RuntimeError(p.stdout+p.stderr)
 p=subprocess.run([str(exe)],capture_output=True,text=True);(B/(name+'.log')).write_text(p.stdout+p.stderr)
 if p.returncode:raise RuntimeError(p.stdout+p.stderr)
 results[name]=p.stdout.strip();print(p.stdout.strip());total+=int(re.search(r'(?:PASS:? |Checks: )(\d+)',p.stdout)[1])
report={'result':'PASS','checks':results,'check_count':total,'live_hardware_access':False};(B/'HOST_TESTS.json').write_text(json.dumps(report,indent=2));(R/'release/NUM_HOST_TESTS.json').write_text(json.dumps(report,indent=2))
