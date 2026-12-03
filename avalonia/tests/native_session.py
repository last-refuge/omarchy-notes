#!/usr/bin/env python3
"""Own a nested compositor/private bus for native comparison, never host input/settings."""
import argparse,hashlib,json,os,shutil,signal,socket,struct,subprocess,tempfile,time
from pathlib import Path

p=argparse.ArgumentParser();p.add_argument('--output',type=Path,required=True);p.add_argument('--dual-drivers',action='store_true',help='Track separate private Wayland and X11 driver processes for cross-stack workflows');a=p.parse_args();a.output=a.output.resolve();a.output.mkdir(parents=True,exist_ok=True)
if not __debug__: raise RuntimeError('Ownership assertions required')
children=[];logs=[];done=False
signal.signal(signal.SIGTERM,lambda *_: globals().__setitem__('done',True));signal.signal(signal.SIGINT,lambda *_: globals().__setitem__('done',True))
def start(name,args,env):
    log=(a.output/(name+'.log')).open('w');logs.append(log);process=subprocess.Popen(args,env=env,stdout=log,stderr=log,start_new_session=True);children.append((name,process));return process
with tempfile.TemporaryDirectory(prefix='nava-') as directory:
    root=Path(directory)
    for name in ('r','config','data','cache','state','services'): (root/name).mkdir(mode=0o700)
    host_runtime=Path(os.environ['XDG_RUNTIME_DIR']); host_socket=Path(os.environ['WAYLAND_DISPLAY']);host_socket=host_socket if host_socket.is_absolute() else host_runtime/host_socket
    host_env=dict(os.environ)
    env=dict(os.environ,XDG_RUNTIME_DIR=str(root/'r'),XDG_CONFIG_HOME=str(root/'config'),XDG_DATA_HOME=str(root/'data'),XDG_CACHE_HOME=str(root/'cache'),XDG_STATE_HOME=str(root/'state'),GSETTINGS_BACKEND='memory',LANG='C.UTF-8',LANGUAGE='en',NO_AT_BRIDGE='0')
    for name in ('DISPLAY','AT_SPI_BUS_ADDRESS','XDG_ACTIVATION_TOKEN','HYPRLAND_INSTANCE_SIGNATURE','XDG_SESSION_ID','DBUS_SESSION_BUS_ADDRESS','DBUS_STARTER_ADDRESS','DBUS_STARTER_BUS_TYPE','NOTIFY_SOCKET','WATCHDOG_USEC','WATCHDOG_PID','MANAGERPID','PULSE_SERVER','PULSE_COOKIE'):env.pop(name,None)
    (root/'services/org.a11y.Bus.service').write_text('[D-BUS Service]\nName=org.a11y.Bus\nExec=/usr/lib/at-spi-bus-launcher\n')
    config=root/'dbus.conf';config.write_text(f'<!DOCTYPE busconfig PUBLIC "-//freedesktop//DTD D-Bus Bus Configuration 1.0//EN" "http://www.freedesktop.org/standards/dbus/1.0/busconfig.dtd"><busconfig><type>session</type><listen>unix:tmpdir={root}/r</listen><auth>EXTERNAL</auth><servicedir>{root}/services</servicedir><policy context="default"><allow send_destination="*" eavesdrop="true"/><allow eavesdrop="true"/><allow own="*"/></policy></busconfig>')
    busfile=root/'bus-address'
    bus=start('private-dbus',['dbus-daemon','--nofork','--config-file='+str(config),'--print-address=1'],env)
    deadline=time.monotonic()+8
    while time.monotonic()<deadline:
        address=(a.output/'private-dbus.log').read_text().splitlines()
        if address and address[0].startswith('unix:'):break
        if bus.poll() is not None:raise RuntimeError('Private bus exited')
        time.sleep(.05)
    env['DBUS_SESSION_BUS_ADDRESS']=address[0]
    lua=root/'hyprland.lua';lua.write_text('''hl.monitor({output="",mode="1440x1000@60",position="0x0",scale=1})
hl.config({xwayland={enabled=true},animations={enabled=false},general={gaps_in=0,gaps_out=0,border_size=0},decoration={rounding=0,shadow={enabled=false},blur={enabled=false}},misc={disable_hyprland_logo=true,disable_splash_rendering=true,force_default_wallpaper=0},debug={disable_logs=false,enable_stdout_logs=true}})
''')
    nested_env=dict(env,WAYLAND_DISPLAY=str(host_socket),LIBSEAT_BACKEND='notes-qa-no-physical-seat',HYPRLAND_NO_SD_VARS='1',HYPRLAND_NO_SD_NOTIFY='1',HYPRLAND_NO_SD_TARGET='1',HYPRLAND_NO_RT='1')
    nest=start('nested-hyprland',['Hyprland','--config',str(lua)],nested_env)
    try:
        deadline=time.monotonic()+20;identity=None
        while time.monotonic()<deadline:
            if nest.poll() is not None:raise RuntimeError('Owned nested compositor exited: '+(a.output/'nested-hyprland.log').read_text()[-2500:])
            for lock in (root/'r/hypr').glob('*/hyprland.lock'):
                lines=lock.read_text().splitlines()
                if len(lines)>=2 and int(lines[0])==nest.pid:identity=(lock.parent.name,lines[1]);break
            if identity:break
            time.sleep(.05)
        assert identity,'No owned compositor identity';env['HYPRLAND_INSTANCE_SIGNATURE'],wayland=identity;private=Path(wayland);private=private if private.is_absolute() else root/'r'/private
        assert private.resolve().is_relative_to(root/'r') and not os.path.samefile(private,host_socket)
        with socket.socket(socket.AF_UNIX,socket.SOCK_STREAM) as peer:
            peer.connect(str(private));pid,uid,_=struct.unpack('3i',peer.getsockopt(socket.SOL_SOCKET,socket.SO_PEERCRED,12))
        assert pid==nest.pid and uid==os.getuid()
        env['WAYLAND_DISPLAY']=str(private)
        log=(a.output/'nested-hyprland.log').read_text();assert "No backend matched name 'notes-qa-no-physical-seat'" in log and 'Wayland backend' in log and 'Seat opened with backend' not in log,log[-1800:]
        deadline=time.monotonic()+15;display=None
        while time.monotonic()<deadline:
            result=subprocess.run(['hyprctl','getenv','DISPLAY'],env=env,capture_output=True,text=True)
            value=result.stdout.strip()
            if value.startswith(':'):display=value;break
            text=(a.output/'nested-hyprland.log').read_text()
            import re
            found=re.search(r'Xwayland.*(?:display|:)(?:[^\n]*?)(:\d+)',text,re.I)
            if found:display=found.group(1);break
            time.sleep(.1)
        assert display,'Private XWayland DISPLAY unavailable';assert display!=host_env.get('DISPLAY');env['DISPLAY']=display
        # Registry and Driver share only this owned private session bus/display.
        subprocess.run(['gdbus','call','--session','--dest','org.a11y.Bus','--object-path','/org/a11y/bus','--method','org.freedesktop.DBus.Properties.Set','org.a11y.Status','IsEnabled','<true>'],env=env,check=True,capture_output=True)
        registry=start('private-atspi-registry',['/usr/lib/at-spi2-registryd'],env)
        driver_path=root/'cua.sock';driver_env=dict(env,CUA_DRIVER_RS_ENABLE_WAYLAND='1')
        driver=start('private-cua-driver',['cua-driver','serve','--no-overlay','--socket',str(driver_path)],driver_env)
        wayland_driver=driver;wayland_driver_path=driver_path
        if a.dual_drivers:
            x11_env=dict(env,CUA_DRIVER_RS_ENABLE_WAYLAND='0');x11_env.pop('WAYLAND_DISPLAY',None)
            driver_path=root/'cua-x11.sock';driver=start('private-cua-x11-driver',['cua-driver','serve','--no-overlay','--socket',str(driver_path)],x11_env)
        ready={'root':str(root),'environment':{k:v for k,v in env.items() if k in {'PATH','HOME','USER','LOGNAME','LANG','LANGUAGE','DISPLAY','WAYLAND_DISPLAY','DBUS_SESSION_BUS_ADDRESS','HYPRLAND_INSTANCE_SIGNATURE','NO_AT_BRIDGE','GSETTINGS_BACKEND','XMODIFIERS','QT_IM_MODULE','GTK_IM_MODULE','GBM_BACKEND','__GLX_VENDOR_LIBRARY_NAME','DRI_PRIME'} or k.startswith('XDG_')},'nested_pid':nest.pid,'bus_pid':bus.pid,'driver_pid':driver.pid,'driver_socket':str(driver_path),'private_socket':str(private),'private_peer_pid':pid,'private_peer_uid':uid,'host_socket':str(host_socket),'host_display':host_env.get('DISPLAY'),'private_display':display,'config_sha256':hashlib.sha256(lua.read_bytes()).hexdigest(),'packages':subprocess.run(['pacman','-Q','hyprland','aquamarine','seatd','xorg-xwayland','fcitx5','orca'],capture_output=True,text=True).stdout.splitlines()}
        ready.update(wayland_driver_pid=wayland_driver.pid,wayland_driver_socket=str(wayland_driver_path),dual_drivers=a.dual_drivers,driver_overlays=False)
        (a.output/'session.json').write_text(json.dumps(ready,indent=2)+'\n');(a.output/'session.json').chmod(0o600);print('READY '+str(a.output/'session.json'),flush=True)
        while not done and not (a.output/'STOP').exists():
            assert nest.poll() is None and bus.poll() is None,'Owned session exited'
            time.sleep(.25)
    finally:
        for name,child in reversed(children):
            if child.poll() is None:
                os.killpg(child.pid,signal.SIGTERM)
                try:child.wait(timeout=5)
                except subprocess.TimeoutExpired:os.killpg(child.pid,signal.SIGKILL);child.wait(timeout=5)
        for log in logs:log.close()
        (a.output/'cleanup.json').write_text(json.dumps([{'name':name,'pid':child.pid,'exit_code':child.returncode} for name,child in children],indent=2)+'\n')
