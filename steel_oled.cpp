#include <gtk/gtk.h>
#include <hidapi/hidapi.h>
#include <fontconfig/fontconfig.h>
#include <json-glib/json-glib.h>
#include <cairo.h>
#include <pango/pangocairo.h>
#include <glib/gstdio.h>
#include <glib-unix.h>

#include <algorithm>
#include <array>
#include <atomic>
#include <chrono>
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <ctime>
#include <filesystem>
#include <glob.h>
#include <fstream>
#include <map>
#include <mutex>
#include <optional>
#include <regex>
#include <sstream>
#include <string>
#include <stdexcept>
#include <tuple>
#include <thread>
#include <vector>
#include <fcntl.h>
#include <signal.h>
#include <unistd.h>
#include <sys/socket.h>
#include <sys/stat.h>
#include <sys/un.h>

namespace fs = std::filesystem;
using Clock = std::chrono::steady_clock;
using namespace std::chrono_literals;

constexpr int W = 128;
constexpr unsigned short VID = 0x1038;
constexpr unsigned short APEX_PID = 0x1612;
constexpr unsigned short DOCK_PID = 0x1290;

struct Element {
    std::string device, scene, id, alignment = "Left";
    int x = 0, y = 0, width = 1, height = 1;
    bool visible = true;
};

struct Notice { std::string app, summary, body; };

struct Settings {
    int song_speed = 12, notification_speed = 12, idle_blank = 10, music_stop = 5;
    int keyboard_notice_min = 8, dock_notice_min = 4;
    int battery_w = 24, battery_h = 11, battery_y = 9;
    int keyboard_battery_w = 18, keyboard_battery_h = 8, keyboard_battery_x = 107, keyboard_battery_y = 2;
    bool hide_dock_battery_music = true, hide_dock_battery_notice = true;
    bool show_keyboard_battery_music = true, show_keyboard_notices = true;
    bool show_dock_notices = true, show_dock_music = true, dark = true;
    std::string accent = "Steel Teal", skip_hotkey = "CTRL ALT, N", gtk_theme_mode = "System";
    std::vector<std::string> ignored;
    std::vector<Element> elements;
};

static std::string config_dir() {
    const char* xdg = std::getenv("XDG_CONFIG_HOME");
    return std::string(xdg ? xdg : (std::string(std::getenv("HOME")) + "/.config")) + "/SteelOLED";
}

static void add_default(Settings& s, const char* d, const char* scene, const char* id,
                        int x, int y, int w, int h) {
    s.elements.push_back({d, scene, id, "Left", x, y, w, h, true});
}

static void default_layout(Settings& s) {
    add_default(s,"Keyboard","Idle","Clock",3,3,122,17); add_default(s,"Keyboard","Idle","Divider",3,23,122,1); add_default(s,"Keyboard","Idle","Date",3,27,122,11);
    add_default(s,"Keyboard","Music","Clock",3,3,100,17); add_default(s,"Keyboard","Music","Divider",3,23,122,1); add_default(s,"Keyboard","Music","Date",3,27,122,11); add_default(s,"Keyboard","Music","Battery",107,2,18,8);
    add_default(s,"Keyboard","Notification","Sender",3,3,122,17); add_default(s,"Keyboard","Notification","Divider",3,23,122,1); add_default(s,"Keyboard","Notification","Message",3,27,122,11);
    add_default(s,"Dock","Idle","Battery",3,9,24,11); add_default(s,"Dock","Idle","Clock",30,5,95,19); add_default(s,"Dock","Idle","Divider",3,27,122,1); add_default(s,"Dock","Idle","Date",3,32,122,13);
    add_default(s,"Dock","Music","Title",3,5,122,19); add_default(s,"Dock","Music","Artist",3,32,122,13); add_default(s,"Dock","Music","Progress",4,42,120,4);
    add_default(s,"Dock","Notification","Sender",3,5,122,19); add_default(s,"Dock","Notification","App",3,32,122,13);
}

static bool json_bool(JsonObject* o, const char* key, bool fallback) {
    return json_object_has_member(o,key) ? json_object_get_boolean_member(o,key) : fallback;
}
static int json_int(JsonObject* o, const char* key, int fallback) {
    return json_object_has_member(o,key) ? json_object_get_int_member(o,key) : fallback;
}
static std::string json_string(JsonObject* o, const char* key, const char* fallback) {
    if (!json_object_has_member(o,key)) return fallback;
    const char* v = json_object_get_string_member(o,key); return v ? v : fallback;
}

static void load_settings(Settings& s) {
    fs::create_directories(config_dir());
    auto path = config_dir() + "/settings.json";
    if (!fs::exists(path)) { default_layout(s); return; }
    JsonParser* parser = json_parser_new(); GError* err = nullptr;
    if (!json_parser_load_from_file(parser,path.c_str(),&err)) {
        if (err) g_error_free(err); g_object_unref(parser); default_layout(s); return;
    }
    JsonObject* o = json_node_get_object(json_parser_get_root(parser));
    s.song_speed=std::clamp(json_int(o,"SongScrollSpeedPixelsPerSecond",12),1,40);
    s.notification_speed=std::clamp(json_int(o,"NotificationScrollSpeedPixelsPerSecond",12),1,40);
    s.idle_blank=std::clamp(json_int(o,"IdleBlankMinutes",10),0,60);
    s.music_stop=std::clamp(json_int(o,"MusicStopIdleSeconds",5),0,60);
    s.keyboard_notice_min=std::clamp(json_int(o,"NotificationMinimumSeconds",8),3,60);
    s.dock_notice_min=std::clamp(json_int(o,"DockNotificationMinimumSeconds",4),2,30);
    s.battery_w=std::clamp(json_int(o,"BatteryIconWidth",24),8,48);
    s.battery_h=std::clamp(json_int(o,"BatteryIconHeight",11),4,24);
    s.battery_y=std::clamp(json_int(o,"BatteryIconTop",9),0,44);
    s.keyboard_battery_w=std::clamp(json_int(o,"KeyboardBatteryWidth",18),8,48);
    s.keyboard_battery_h=std::clamp(json_int(o,"KeyboardBatteryHeight",8),4,24);
    s.keyboard_battery_x=std::clamp(json_int(o,"KeyboardBatteryLeft",107),0,120);
    s.keyboard_battery_y=std::clamp(json_int(o,"KeyboardBatteryTop",2),0,36);
    s.hide_dock_battery_music=json_bool(o,"HideDockBatteryDuringMusic",true);
    s.hide_dock_battery_notice=json_bool(o,"HideDockBatteryDuringNotifications",true);
    s.show_keyboard_battery_music=json_bool(o,"ShowKeyboardBatteryDuringMusic",true);
    s.show_keyboard_notices=json_bool(o,"ShowNotificationsOnKeyboard",true);
    s.show_dock_notices=json_bool(o,"ShowNotificationsOnDock",true);
    s.show_dock_music=json_bool(o,"ShowNowPlayingOnDock",true);
    s.dark=json_bool(o,"DarkMode",true);
    s.gtk_theme_mode=json_string(o,"GtkThemeMode","System");
    if(s.gtk_theme_mode!="System"&&s.gtk_theme_mode!="Light"&&s.gtk_theme_mode!="Dark")s.gtk_theme_mode="System";
    s.accent=json_string(o,"AccentTheme","Steel Teal");
    s.skip_hotkey=json_string(o,"SkipHotkey","CTRL ALT, N");
    if (json_object_has_member(o,"IgnoredApps")) {
        JsonArray* a=json_object_get_array_member(o,"IgnoredApps");
        for (guint i=0;i<json_array_get_length(a);++i) { const char* v=json_array_get_string_element(a,i); if(v&&*v)s.ignored.emplace_back(v); }
    }
    if (json_object_has_member(o,"ScreenElements")) {
        JsonArray* a=json_object_get_array_member(o,"ScreenElements");
        for (guint i=0;i<json_array_get_length(a);++i) {
            JsonObject* e=json_array_get_object_element(a,i); if(!e)continue;
            Element el;
            el.device=json_string(e,"Device","Dock"); el.scene=json_string(e,"Scene","Idle"); el.id=json_string(e,"Id","Clock");
            el.alignment=json_string(e,"Alignment","Left"); el.x=json_int(e,"X",3); el.y=json_int(e,"Y",3);
            el.width=json_int(e,"Width",32); el.height=json_int(e,"Height",12); el.visible=json_bool(e,"Visible",true);
            s.elements.push_back(std::move(el));
        }
    }
    g_object_unref(parser);
    if(s.elements.empty()) default_layout(s);
}

static void save_settings(const Settings& s) {
    JsonBuilder* b=json_builder_new(); json_builder_begin_object(b);
    auto integer=[&](const char*k,int v){json_builder_set_member_name(b,k);json_builder_add_int_value(b,v);};
    auto boolean=[&](const char*k,bool v){json_builder_set_member_name(b,k);json_builder_add_boolean_value(b,v);};
    auto string=[&](const char*k,const std::string&v){json_builder_set_member_name(b,k);json_builder_add_string_value(b,v.c_str());};
    integer("SongScrollSpeedPixelsPerSecond",s.song_speed); integer("NotificationScrollSpeedPixelsPerSecond",s.notification_speed); integer("IdleBlankMinutes",s.idle_blank); integer("MusicStopIdleSeconds",s.music_stop);
    integer("NotificationMinimumSeconds",s.keyboard_notice_min); integer("DockNotificationMinimumSeconds",s.dock_notice_min);
    integer("BatteryIconWidth",s.battery_w); integer("BatteryIconHeight",s.battery_h); integer("BatteryIconTop",s.battery_y);
    integer("KeyboardBatteryWidth",s.keyboard_battery_w); integer("KeyboardBatteryHeight",s.keyboard_battery_h); integer("KeyboardBatteryLeft",s.keyboard_battery_x); integer("KeyboardBatteryTop",s.keyboard_battery_y);
    boolean("HideDockBatteryDuringMusic",s.hide_dock_battery_music); boolean("HideDockBatteryDuringNotifications",s.hide_dock_battery_notice);
    boolean("ShowKeyboardBatteryDuringMusic",s.show_keyboard_battery_music); boolean("ShowNotificationsOnKeyboard",s.show_keyboard_notices);
    boolean("ShowNotificationsOnDock",s.show_dock_notices); boolean("ShowNowPlayingOnDock",s.show_dock_music); boolean("DarkMode",s.dark);
    string("AccentTheme",s.accent); string("SkipHotkey",s.skip_hotkey); string("GtkThemeMode",s.gtk_theme_mode);
    json_builder_set_member_name(b,"IgnoredApps"); json_builder_begin_array(b); for(auto&v:s.ignored)json_builder_add_string_value(b,v.c_str()); json_builder_end_array(b);
    json_builder_set_member_name(b,"ScreenElements"); json_builder_begin_array(b);
    for(auto&e:s.elements){json_builder_begin_object(b);string("Device",e.device);string("Scene",e.scene);string("Id",e.id);string("Alignment",e.alignment);integer("X",e.x);integer("Y",e.y);integer("Width",e.width);integer("Height",e.height);boolean("Visible",e.visible);json_builder_end_object(b);}
    json_builder_end_array(b); json_builder_end_object(b);
    JsonGenerator* gen=json_generator_new(); JsonNode* root=json_builder_get_root(b); json_generator_set_root(gen,root); json_generator_set_pretty(gen,TRUE);
    gsize len=0; gchar* data=json_generator_to_data(gen,&len); std::string path=config_dir()+"/settings.json",tmp=path+".tmp";
    g_file_set_contents(tmp.c_str(),data,len,nullptr); g_rename(tmp.c_str(),path.c_str());
    g_free(data); json_node_free(root); g_object_unref(gen); g_object_unref(b);
}

struct ReportCaps { int feature=0, output=0, input=0; };
static ReportCaps report_caps(hid_device* h) {
    std::array<unsigned char,4096> d{}; int n=hid_get_report_descriptor(h,d.data(),d.size());
    std::map<int,int> bits[3]; int size=0,count=0,id=0;
    for(int i=0;i<n;) {
        unsigned char prefix=d[i++];
        if(prefix==0xFE){if(i+1>=n)break; int len=d[i]; i+=2+len; continue;}
        int sz=prefix&3; if(sz==3)sz=4; if(i+sz>n)break;
        unsigned int value=0; for(int j=0;j<sz;++j)value|=unsigned(d[i++])<<(8*j);
        int type=(prefix>>2)&3,tag=(prefix>>4)&15;
        if(type==1){if(tag==7)size=value;else if(tag==8)id=value;else if(tag==9)count=value;}
        else if(type==0&&(tag==8||tag==9||tag==11)) {int kind=tag==8?0:tag==9?1:2;bits[kind][id]+=size*count;}
    }
    auto maxlen=[](auto& m){int n=0;for(auto [id,b]:m)n=std::max(n,(b+7)/8+1);return n;};
    return {maxlen(bits[2]),maxlen(bits[1]),maxlen(bits[0])};
}

struct Device { hid_device* handle=nullptr; unsigned short pid=0; int height=0; int feature_len=0,output_len=0,input_len=0; std::string path; };

static bool register_windows_fonts() {
    const char* configured=std::getenv("STEEL_OLED_WINDOWS_FONTS"); std::vector<std::string> paths;
    if(configured)paths.emplace_back(configured);
    for(const char* pattern:{"/run/media/*/*/Windows/Fonts","/media/*/*/Windows/Fonts","/mnt/*/Windows/Fonts","/Windows/Fonts"}) {
        glob_t g{}; if(glob(pattern,0,nullptr,&g)==0)for(size_t i=0;i<g.gl_pathc;++i)paths.emplace_back(g.gl_pathv[i]); globfree(&g);
    }
    for(auto&p:paths) if(fs::exists(p+"/segoeui.ttf")&&fs::exists(p+"/consola.ttf")) {
        FcConfig* c=FcConfigGetCurrent(); if(c&&FcConfigAppFontAddDir(c,reinterpret_cast<const FcChar8*>(p.c_str()))){FcConfigBuildFonts(c);return true;}
    }
    return false;
}

static std::string clean_text(std::string s) {
    s.erase(std::remove_if(s.begin(),s.end(),[](unsigned char c){return c<0x20&&c!='\t';}),s.end()); return s;
}

static std::pair<int,int> keyboard_retention_shift() {
    const auto step=(std::time(nullptr)/30)%4;
    return {step==1||step==2?1:0,step==2||step==3?1:0};
}

static cairo_surface_t* battery_surface(int bars) {
    auto* s=cairo_image_surface_create(CAIRO_FORMAT_ARGB32,32,13); auto*c=cairo_create(s);
    cairo_set_antialias(c,CAIRO_ANTIALIAS_NONE); cairo_set_source_rgb(c,0,0,0); cairo_paint(c); cairo_set_source_rgb(c,1,1,1);
    const char* mask[]={"..........",".########.","##########","##......##","##......##","##......##","##......##","###....###","####..####","####..####","####..####","####..####"};
    for(int y=0;y<12;++y)for(int x=0;x<10;++x)if(mask[y][x]=='#')cairo_rectangle(c,x,y,1,1); cairo_fill(c);
    cairo_set_line_width(c,1);cairo_rectangle(c,13.5,1.5,16,11);cairo_stroke(c);cairo_rectangle(c,30,5,2,3);
    for(int i=0;i<std::clamp(bars,0,4);++i)cairo_rectangle(c,14+i*4,2,3,10);cairo_fill(c);cairo_destroy(c);return s;
}

static std::vector<unsigned char> render_frame(int height,const std::vector<Element>& elements,
        const std::map<std::string,std::string>& text,const std::optional<double>& progress,
        const std::optional<int>& battery,int shift_x,int shift_y,int scroll_speed,
        Clock::time_point started) {
    auto* surface=cairo_image_surface_create(CAIRO_FORMAT_ARGB32,W,height); auto*c=cairo_create(surface);
    cairo_set_source_rgb(c,0,0,0);cairo_paint(c);
    cairo_font_options_t* fo=cairo_font_options_create();cairo_font_options_set_antialias(fo,CAIRO_ANTIALIAS_NONE);cairo_font_options_set_hint_style(fo,CAIRO_HINT_STYLE_FULL);cairo_font_options_set_hint_metrics(fo,CAIRO_HINT_METRICS_ON);cairo_set_font_options(c,fo);cairo_font_options_destroy(fo);
    auto now=std::chrono::system_clock::to_time_t(std::chrono::system_clock::now());std::tm tm{};localtime_r(&now,&tm);char clockbuf[16],datebuf[64];strftime(clockbuf,sizeof clockbuf,"%H:%M",&tm);strftime(datebuf,sizeof datebuf,"%a  %d %b %Y",&tm);
    std::map<std::string,std::string> values{{"Clock",clockbuf},{"Date",datebuf}};values.insert(text.begin(),text.end());
    auto elapsed=std::chrono::duration<double>(Clock::now()-started).count()-1.0;int offset=elapsed<=0?0:int(elapsed*scroll_speed);
    for(auto&e:elements){if(!e.visible)continue;int x=e.x+shift_x,y=e.y+shift_y;
        if(e.id=="Divider"){cairo_set_source_rgb(c,1,1,1);cairo_set_line_width(c,1);cairo_move_to(c,x,y+e.height/2+0.5);cairo_line_to(c,x+e.width-1,y+e.height/2+0.5);cairo_stroke(c);continue;}
        if(e.id=="Battery"){
            if(!battery)continue;auto* icon=battery_surface(*battery);cairo_save(c);cairo_translate(c,x,y);cairo_scale(c,e.width/32.0,e.height/13.0);cairo_set_source_surface(c,icon,0,0);cairo_pattern_set_filter(cairo_get_source(c),CAIRO_FILTER_NEAREST);cairo_rectangle(c,0,0,32,13);cairo_fill(c);cairo_restore(c);cairo_surface_destroy(icon);continue;
        }
        if(e.id=="Progress"){
            if(!progress)continue;int cy=y+e.height/2;cairo_set_source_rgb(c,105./255,105./255,105./255);cairo_set_line_width(c,1);cairo_move_to(c,x,cy+0.5);cairo_line_to(c,x+e.width-1,cy+0.5);cairo_stroke(c);
            int mx=x+int(std::nearbyint((e.width-1)*std::clamp(*progress,0.0,1.0)));cairo_set_source_rgb(c,1,1,1);cairo_rectangle(c,mx-2,cy-2,5,5);cairo_fill(c);continue;
        }
        auto it=values.find(e.id);if(it==values.end()||it->second.empty())continue;std::string value=clean_text(it->second);
        bool large=e.id=="Clock"||e.id=="Sender"||e.id=="Title";int px=height==40?(large?12:9):(large?15:9);
        const char* family=(e.id=="Date"||e.id=="Artist"||e.id=="Message"||e.id=="App")?"Consolas":"Segoe UI";
        PangoLayout* layout=pango_cairo_create_layout(c);PangoFontDescription* desc=pango_font_description_new();pango_font_description_set_family(desc,family);pango_font_description_set_weight(desc,large?PANGO_WEIGHT_BOLD:PANGO_WEIGHT_NORMAL);pango_font_description_set_absolute_size(desc,px*PANGO_SCALE);pango_layout_set_font_description(layout,desc);pango_layout_set_single_paragraph_mode(layout,TRUE);pango_layout_set_text(layout,value.c_str(),-1);
        int tw=0,th=0;pango_layout_get_pixel_size(layout,&tw,&th);int measured=tw+3;double draw_x=x;
        if(measured<=e.width){if(e.alignment=="Center")draw_x+=(e.width-measured)/2.0;else if(e.alignment=="Right")draw_x+=e.width-measured;}
        // Match the Windows renderer: the clock is a stationary status readout;
        // long text fields use the horizontal marquee offset.
        else draw_x-=(e.id=="Clock"?0:offset)%std::max(1,measured+28);
        cairo_save(c);cairo_rectangle(c,x,y,e.width,e.height);cairo_clip(c);cairo_set_source_rgb(c,e.visible?1:0.4,e.visible?1:0.4,e.visible?1:0.4);cairo_move_to(c,draw_x,y);pango_cairo_show_layout(c,layout);
        if(measured>e.width){cairo_move_to(c,draw_x+measured+28,y);pango_cairo_show_layout(c,layout);}cairo_restore(c);pango_font_description_free(desc);g_object_unref(layout);
    }
    cairo_surface_flush(surface);int stride=cairo_image_surface_get_stride(surface);unsigned char* data=cairo_image_surface_get_data(surface);std::vector<unsigned char> bits(height==40?640:128*6,0);
    for(int y=0;y<height;++y)for(int x=0;x<W;++x){unsigned char r=data[y*stride+x*4+2];if(r<=80)continue;if(height==40)bits[y*16+x/8]|=0x80>>(x%8);else bits[(y/8)*W+x]|=1<<(y&7);}
    cairo_destroy(c);cairo_surface_destroy(surface);return bits;
}

struct App {
    GtkApplication* app=nullptr; GtkWidget* window=nullptr; GtkWidget* device_label=nullptr; GtkWidget* mode_label=nullptr; GtkWidget* preview=nullptr;
    GDBusConnection* tray_bus=nullptr; guint tray_item_registration=0,tray_menu_registration=0; bool app_held=false,start_hidden=false;
    GDBusConnection* system_bus=nullptr; guint sleep_subscription=0,shutdown_subscription=0,term_signal_source=0,int_signal_source=0;
    Settings settings; std::map<unsigned short,Device> devices; std::mutex hid_mutex,notice_mutex;
    std::vector<Notice> notices; std::optional<Notice> current_notice; Clock::time_point keyboard_notice_until{},dock_notice_until{},notice_until{};
    std::string title,artist,status; bool paused=false; Clock::time_point stopped_at{},song_started=Clock::now(),notice_started=Clock::now(),last_activity=Clock::now();
    std::optional<double> progress;std::optional<int>battery;bool headset_offline=false; bool windows_fonts=false;
    Clock::time_point last_battery_poll{};
    static void activate(GtkApplication*,gpointer p){auto*a=static_cast<App*>(p);if(a->window)a->show_window();else a->build_ui();}
    void set_label(GtkWidget*w,const std::string&s){gtk_label_set_text(GTK_LABEL(w),s.c_str());}
    void build_ui(); void connect_devices(); bool tick(); void start_workers(); void media_poll(); void notice_worker(); void ipc_worker(); void draw_devices(); void show_settings(); void show_layout_editor(); void save_hotkey(); void apply_gtk_theme(); void setup_tray(); void setup_power_events(); void blank_devices(); void show_window(); void quit_app();
    std::vector<Element> scene(const std::string&d,const std::string&s){std::vector<Element>v;for(auto&e:settings.elements)if(e.device==d&&e.scene==s)v.push_back(e);return v;}
    void accept_notice(Notice n){for(auto&f:settings.ignored){auto lower=[](std::string x){std::transform(x.begin(),x.end(),x.begin(),[](unsigned char c){return std::tolower(c);});return x;};if(lower(n.app).find(lower(f))!=std::string::npos)return;}if(current_notice)notices.push_back(std::move(n));else{current_notice=std::move(n);notice_started=Clock::now();keyboard_notice_until=notice_started+std::chrono::seconds(settings.keyboard_notice_min);dock_notice_until=notice_started+std::chrono::seconds(settings.dock_notice_min);notice_until=std::max(keyboard_notice_until,dock_notice_until);last_activity=notice_started;}}
    void skip_notice(){std::lock_guard<std::mutex>g(notice_mutex);current_notice.reset();if(!notices.empty()){current_notice=notices.front();notices.erase(notices.begin());notice_started=Clock::now();keyboard_notice_until=notice_started+std::chrono::seconds(settings.keyboard_notice_min);dock_notice_until=notice_started+std::chrono::seconds(settings.dock_notice_min);notice_until=std::max(keyboard_notice_until,dock_notice_until);}else notice_until=Clock::now();}
};

static const char* tray_xml=R"XML(<node>
 <interface name='org.kde.StatusNotifierItem'>
  <method name='Activate'><arg type='i' direction='in'/><arg type='i' direction='in'/></method>
  <method name='SecondaryActivate'><arg type='i' direction='in'/><arg type='i' direction='in'/></method>
  <method name='ContextMenu'><arg type='i' direction='in'/><arg type='i' direction='in'/></method>
  <method name='Scroll'><arg type='i' direction='in'/><arg type='s' direction='in'/></method>
  <property name='Category' type='s' access='read'/><property name='Id' type='s' access='read'/>
  <property name='Title' type='s' access='read'/><property name='Status' type='s' access='read'/>
  <property name='WindowId' type='u' access='read'/><property name='IconName' type='s' access='read'/>
  <property name='IconPixmap' type='a(iiay)' access='read'/><property name='OverlayIconName' type='s' access='read'/>
  <property name='OverlayIconPixmap' type='a(iiay)' access='read'/><property name='AttentionIconName' type='s' access='read'/>
  <property name='AttentionIconPixmap' type='a(iiay)' access='read'/><property name='AttentionMovieName' type='s' access='read'/>
  <property name='ToolTip' type='(sa(iiay)ss)' access='read'/><property name='ItemIsMenu' type='b' access='read'/>
  <property name='Menu' type='o' access='read'/>
 </interface>
 <interface name='com.canonical.dbusmenu'>
  <method name='GetLayout'><arg type='i' direction='in'/><arg type='i' direction='in'/><arg type='as' direction='in'/><arg type='u' direction='out'/><arg type='(ia{sv}av)' direction='out'/></method>
  <method name='GetGroupProperties'><arg type='ai' direction='in'/><arg type='as' direction='in'/><arg type='a(ia{sv})' direction='out'/></method>
  <method name='GetProperty'><arg type='i' direction='in'/><arg type='s' direction='in'/><arg type='v' direction='out'/></method>
  <method name='Event'><arg type='i' direction='in'/><arg type='s' direction='in'/><arg type='v' direction='in'/><arg type='u' direction='in'/></method>
  <method name='AboutToShow'><arg type='i' direction='in'/><arg type='b' direction='out'/></method>
  <property name='Version' type='u' access='read'/><property name='TextDirection' type='s' access='read'/>
  <property name='Status' type='s' access='read'/><property name='IconThemePath' type='as' access='read'/>
 </interface>
</node>)XML";

static GVariant* tray_item_properties(const gchar* name){
    if(g_str_equal(name,"Category"))return g_variant_new_string("ApplicationStatus");
    if(g_str_equal(name,"Id"))return g_variant_new_string("SteelOLED");
    if(g_str_equal(name,"Title"))return g_variant_new_string("Steel OLED Companion");
    if(g_str_equal(name,"Status"))return g_variant_new_string("Active");
    if(g_str_equal(name,"WindowId"))return g_variant_new_uint32(0);
    if(g_str_equal(name,"IconName"))return g_variant_new_string("preferences-system");
    if(g_str_equal(name,"OverlayIconName")||g_str_equal(name,"AttentionIconName")||g_str_equal(name,"AttentionMovieName"))return g_variant_new_string("");
    if(g_str_equal(name,"IconPixmap")||g_str_equal(name,"OverlayIconPixmap")||g_str_equal(name,"AttentionIconPixmap"))return g_variant_new_array(G_VARIANT_TYPE("(iiay)"),nullptr,0);
    if(g_str_equal(name,"ToolTip"))return g_variant_new("(s@a(iiay)ss)","",g_variant_new_array(G_VARIANT_TYPE("(iiay)"),nullptr,0),"Steel OLED Companion","OLED displays running");
    if(g_str_equal(name,"ItemIsMenu"))return g_variant_new_boolean(FALSE);
    if(g_str_equal(name,"Menu"))return g_variant_new_object_path("/com/steelseries/SteelOLED/Menu");
    return nullptr;
}

static GVariant* tray_menu_node(int id){
    GVariantBuilder props;g_variant_builder_init(&props,G_VARIANT_TYPE("a{sv}"));
    if(id==0){g_variant_builder_add(&props,"{sv}","children-display",g_variant_new_string("submenu"));}
    else {g_variant_builder_add(&props,"{sv}","label",g_variant_new_string(id==1?"Show Steel OLED Companion":"Quit"));g_variant_builder_add(&props,"{sv}","enabled",g_variant_new_boolean(TRUE));g_variant_builder_add(&props,"{sv}","visible",g_variant_new_boolean(TRUE));}
    GVariantBuilder children;g_variant_builder_init(&children,G_VARIANT_TYPE("av"));
    if(id==0){g_variant_builder_add_value(&children,g_variant_new_variant(tray_menu_node(1)));g_variant_builder_add_value(&children,g_variant_new_variant(tray_menu_node(2)));}
    return g_variant_new("(i@a{sv}@av)",id,g_variant_builder_end(&props),g_variant_builder_end(&children));
}

static GVariant* tray_menu_item_properties(int id){
    GVariantBuilder b;g_variant_builder_init(&b,G_VARIANT_TYPE("a{sv}"));
    if(id==0)g_variant_builder_add(&b,"{sv}","children-display",g_variant_new_string("submenu"));
    else {g_variant_builder_add(&b,"{sv}","label",g_variant_new_string(id==1?"Show Steel OLED Companion":"Quit"));g_variant_builder_add(&b,"{sv}","enabled",g_variant_new_boolean(TRUE));g_variant_builder_add(&b,"{sv}","visible",g_variant_new_boolean(TRUE));}
    return g_variant_builder_end(&b);
}

static void tray_method_call(GDBusConnection*,const gchar*,const gchar*,const gchar*iface,const gchar*method,GVariant*params,GDBusMethodInvocation*inv,gpointer data){
    auto*a=static_cast<App*>(data);
    if(g_str_equal(iface,"org.kde.StatusNotifierItem")){
        if(g_str_equal(method,"Activate")||g_str_equal(method,"SecondaryActivate")){a->show_window();g_dbus_method_invocation_return_value(inv,nullptr);return;}
        if(g_str_equal(method,"ContextMenu")||g_str_equal(method,"Scroll")){g_dbus_method_invocation_return_value(inv,nullptr);return;}
    }else if(g_str_equal(iface,"com.canonical.dbusmenu")){
        if(g_str_equal(method,"GetLayout")){g_dbus_method_invocation_return_value(inv,g_variant_new("(u@(ia{sv}av))",1,tray_menu_node(0)));return;}
        if(g_str_equal(method,"GetGroupProperties")){GVariantBuilder out;g_variant_builder_init(&out,G_VARIANT_TYPE("a(ia{sv})"));GVariant*ids=nullptr,*names=nullptr;g_variant_get(params,"(@ai@as)",&ids,&names);GVariantIter iter;gint id;g_variant_iter_init(&iter,ids);while(g_variant_iter_next(&iter,"i",&id))if(id>=0&&id<=2)g_variant_builder_add(&out,"(i@a{sv})",id,tray_menu_item_properties(id));g_variant_unref(ids);g_variant_unref(names);g_dbus_method_invocation_return_value(inv,g_variant_new("(@a(ia{sv}))",g_variant_builder_end(&out)));return;}
        if(g_str_equal(method,"GetProperty")){gint id;const gchar*prop;g_variant_get(params,"(i&s)",&id,&prop);GVariant*p=id>=0&&id<=2?tray_menu_item_properties(id):nullptr;GVariant*v=p?g_variant_lookup_value(p,prop,nullptr):nullptr;if(!v)v=g_variant_ref_sink(g_variant_new_string(""));g_dbus_method_invocation_return_value(inv,g_variant_new("(v)",v));g_variant_unref(v);return;}
        if(g_str_equal(method,"Event")){gint id;const gchar*event;GVariant*event_data=nullptr;guint timestamp;g_variant_get(params,"(i&s@vu)",&id,&event,&event_data,&timestamp);if(g_str_equal(event,"clicked")){if(id==1)a->show_window();else if(id==2)a->quit_app();}g_variant_unref(event_data);g_dbus_method_invocation_return_value(inv,nullptr);return;}
        if(g_str_equal(method,"AboutToShow")){g_dbus_method_invocation_return_value(inv,g_variant_new("(b)",FALSE));return;}
    }
    g_dbus_method_invocation_return_dbus_error(inv,"org.freedesktop.DBus.Error.UnknownMethod","Unsupported tray operation");
}

static GVariant* tray_get_property(GDBusConnection*,const gchar*,const gchar*,const gchar*iface,const gchar*name,GError**,gpointer){
    if(g_str_equal(iface,"org.kde.StatusNotifierItem"))return tray_item_properties(name);
    if(g_str_equal(iface,"com.canonical.dbusmenu")){if(g_str_equal(name,"Version"))return g_variant_new_uint32(3);if(g_str_equal(name,"TextDirection"))return g_variant_new_string("ltr");if(g_str_equal(name,"Status"))return g_variant_new_string("normal");if(g_str_equal(name,"IconThemePath"))return g_variant_new_strv(nullptr,0);}
    return nullptr;
}

static const GDBusInterfaceVTable tray_vtable={tray_method_call,tray_get_property,nullptr,{nullptr}};

void App::show_window(){if(!window)return;gtk_window_present(GTK_WINDOW(window));}
void App::quit_app(){g_application_quit(G_APPLICATION(app));}
void App::setup_tray(){
    tray_bus=g_application_get_dbus_connection(G_APPLICATION(app));if(!tray_bus)return;
    GError*error=nullptr;GDBusNodeInfo*node=g_dbus_node_info_new_for_xml(tray_xml,&error);if(!node){if(error)g_error_free(error);return;}
    auto*item=g_dbus_node_info_lookup_interface(node,"org.kde.StatusNotifierItem");auto*menu=g_dbus_node_info_lookup_interface(node,"com.canonical.dbusmenu");
    tray_item_registration=g_dbus_connection_register_object(tray_bus,"/com/steelseries/SteelOLED/Item",item,&tray_vtable,this,nullptr,&error);if(error){g_warning("Could not create OLED tray item: %s",error->message);g_clear_error(&error);}
    tray_menu_registration=g_dbus_connection_register_object(tray_bus,"/com/steelseries/SteelOLED/Menu",menu,&tray_vtable,this,nullptr,&error);if(error){g_warning("Could not create OLED tray menu: %s",error->message);g_clear_error(&error);}
    g_dbus_connection_call(tray_bus,"org.kde.StatusNotifierWatcher","/StatusNotifierWatcher","org.kde.StatusNotifierWatcher","RegisterStatusNotifierItem",g_variant_new("(s)","/com/steelseries/SteelOLED/Item"),nullptr,G_DBUS_CALL_FLAGS_NONE,2000,nullptr,+[](GObject*source,GAsyncResult*result,gpointer){GError*e=nullptr;GVariant*r=g_dbus_connection_call_finish(G_DBUS_CONNECTION(source),result,&e);if(r)g_variant_unref(r);if(e){g_warning("No StatusNotifier tray watcher is available; run a tray host such as Waybar with its tray enabled. (%s)",e->message);g_error_free(e);}},nullptr);
    g_dbus_node_info_unref(node);
}

static std::optional<std::string> command_output(const char* command){FILE*f=popen(command,"r");if(!f)return{};std::string out;char b[512];while(fgets(b,sizeof b,f))out+=b;int rc=pclose(f);if(rc!=0)return{};while(!out.empty()&&(out.back()=='\n'||out.back()=='\r'))out.pop_back();return out;}

void App::connect_devices(){std::lock_guard<std::mutex>guard(hid_mutex);for(auto&[p,d]:devices)if(d.handle)hid_close(d.handle);devices.clear();hid_device_info* list=hid_enumerate(VID,0);std::vector<std::string>found;
    for(auto*i=list;i;i=i->next){if(i->vendor_id!=VID||(i->product_id!=APEX_PID&&i->product_id!=DOCK_PID))continue;int iface=i->interface_number;int want=i->product_id==APEX_PID?1:0;if(iface!=want||devices.count(i->product_id))continue;hid_device*h=hid_open_path(i->path);if(!h)continue;auto cap=report_caps(h);int minimum=i->product_id==APEX_PID?643:770;cap.feature=std::max(cap.feature,minimum);cap.output=std::max(cap.output,32);cap.input=std::max(cap.input,32);Device d{h,i->product_id,i->product_id==APEX_PID?40:48,cap.feature,cap.output,cap.input,i->path?i->path:""};devices.emplace(i->product_id,std::move(d));found.push_back(i->product_id==APEX_PID?"Apex 7":"Arctis Pro Wireless");}
    hid_free_enumeration(list);std::string line=found.empty()?"No writable OLED interface opened. Run Install-HID-Permissions.sh and reconnect the devices.":"Connected: ";for(size_t i=0;i<found.size();++i){if(i)line+=", ";line+=found[i];}set_label(device_label,line);
}

void App::blank_devices(){
    std::lock_guard<std::mutex>guard(hid_mutex);
    for(auto&[pid,d]:devices){
        if(!d.handle||d.feature_len<2)continue;
        std::vector<unsigned char>report(d.feature_len,0);
        report[0]=0;report[1]=pid==APEX_PID?0x61:0xD2;
        hid_send_feature_report(d.handle,report.data(),report.size());
    }
}

void App::setup_power_events(){
    GError*error=nullptr;system_bus=g_bus_get_sync(G_BUS_TYPE_SYSTEM,nullptr,&error);
    if(!system_bus){if(error){g_warning("Could not listen for system suspend and shutdown events: %s",error->message);g_error_free(error);}return;}
    auto callback=+[](GDBusConnection*,const gchar*,const gchar*,const gchar*,const gchar*signal,GVariant*parameters,gpointer data){
        auto*a=static_cast<App*>(data);gboolean active=FALSE;g_variant_get(parameters,"(b)",&active);
        if(g_str_equal(signal,"PrepareForSleep")){if(active)a->blank_devices();else a->draw_devices();}
        else if(active)a->blank_devices();
    };
    sleep_subscription=g_dbus_connection_signal_subscribe(system_bus,"org.freedesktop.login1","org.freedesktop.login1.Manager","PrepareForSleep","/org/freedesktop/login1",nullptr,G_DBUS_SIGNAL_FLAGS_NONE,callback,this,nullptr);
    shutdown_subscription=g_dbus_connection_signal_subscribe(system_bus,"org.freedesktop.login1","org.freedesktop.login1.Manager","PrepareForShutdown","/org/freedesktop/login1",nullptr,G_DBUS_SIGNAL_FLAGS_NONE,callback,this,nullptr);
    term_signal_source=g_unix_signal_add(SIGTERM,+[](gpointer data)->gboolean{auto*a=static_cast<App*>(data);a->blank_devices();g_application_quit(G_APPLICATION(a->app));return G_SOURCE_REMOVE;},this);
    int_signal_source=g_unix_signal_add(SIGINT,+[](gpointer data)->gboolean{auto*a=static_cast<App*>(data);a->blank_devices();g_application_quit(G_APPLICATION(a->app));return G_SOURCE_REMOVE;},this);
}

static gboolean gtk_theme_system_dark=FALSE;
static bool gtk_theme_baseline_captured=false;
void App::apply_gtk_theme(){GtkSettings*gtk_settings=gtk_settings_get_for_display(gdk_display_get_default());if(!gtk_settings)return;GParamSpec*property=g_object_class_find_property(G_OBJECT_GET_CLASS(gtk_settings),"gtk-application-prefer-dark-theme");if(!property)return;if(!gtk_theme_baseline_captured){g_object_get(gtk_settings,"gtk-application-prefer-dark-theme",&gtk_theme_system_dark,nullptr);gtk_theme_baseline_captured=true;}gboolean prefer_dark=settings.gtk_theme_mode=="Dark"?TRUE:settings.gtk_theme_mode=="Light"?FALSE:gtk_theme_system_dark;g_object_set(gtk_settings,"gtk-application-prefer-dark-theme",prefer_dark,nullptr);}

static gboolean main_window_close_request(GtkWindow*,gpointer data){auto*a=static_cast<App*>(data);if(a->window)gtk_widget_set_visible(a->window,FALSE);return TRUE;}
void App::build_ui(){apply_gtk_theme();window=gtk_application_window_new(app);gtk_window_set_title(GTK_WINDOW(window),"Steel OLED Companion");gtk_window_set_default_size(GTK_WINDOW(window),940,600);g_signal_connect(window,"close-request",G_CALLBACK(main_window_close_request),this);GtkWidget*root=gtk_box_new(GTK_ORIENTATION_VERTICAL,18);gtk_widget_set_margin_top(root,26);gtk_widget_set_margin_bottom(root,24);gtk_widget_set_margin_start(root,30);gtk_widget_set_margin_end(root,30);
    GtkWidget*header=gtk_box_new(GTK_ORIENTATION_VERTICAL,4);GtkWidget*t=gtk_label_new("Steel OLED Companion");gtk_widget_add_css_class(t,"title-1");gtk_widget_set_halign(t,GTK_ALIGN_START);GtkWidget*sub=gtk_label_new("Your SteelSeries displays, now playing and desktop notifications.");gtk_widget_set_halign(sub,GTK_ALIGN_START);gtk_widget_add_css_class(sub,"dim-label");gtk_box_append(GTK_BOX(header),t);gtk_box_append(GTK_BOX(header),sub);gtk_box_append(GTK_BOX(root),header);
    GtkWidget*cards=gtk_box_new(GTK_ORIENTATION_HORIZONTAL,14);gtk_widget_set_vexpand(cards,TRUE);GtkWidget*device_card=gtk_box_new(GTK_ORIENTATION_VERTICAL,12);gtk_widget_add_css_class(device_card,"card");gtk_widget_set_size_request(device_card,300,-1);GtkWidget*device_title=gtk_label_new("CONNECTED DISPLAYS");gtk_widget_add_css_class(device_title,"heading");gtk_widget_set_halign(device_title,GTK_ALIGN_START);device_label=gtk_label_new("Searching for OLEDs…");gtk_label_set_wrap(GTK_LABEL(device_label),TRUE);gtk_label_set_xalign(GTK_LABEL(device_label),0);gtk_label_set_yalign(GTK_LABEL(device_label),0);gtk_widget_set_vexpand(device_label,TRUE);GtkWidget*renderer_title=gtk_label_new("RENDERER");gtk_widget_add_css_class(renderer_title,"heading");gtk_widget_set_halign(renderer_title,GTK_ALIGN_START);mode_label=gtk_label_new(windows_fonts?"Windows Segoe UI and Consolas fonts loaded":"GTK / Cairo rendering active");gtk_label_set_wrap(GTK_LABEL(mode_label),TRUE);gtk_label_set_xalign(GTK_LABEL(mode_label),0);gtk_box_append(GTK_BOX(device_card),device_title);gtk_box_append(GTK_BOX(device_card),device_label);gtk_box_append(GTK_BOX(device_card),gtk_separator_new(GTK_ORIENTATION_HORIZONTAL));gtk_box_append(GTK_BOX(device_card),renderer_title);gtk_box_append(GTK_BOX(device_card),mode_label);
    GtkWidget*media_card=gtk_box_new(GTK_ORIENTATION_VERTICAL,12);gtk_widget_add_css_class(media_card,"card");gtk_widget_set_hexpand(media_card,TRUE);GtkWidget*media_title=gtk_label_new("NOW PLAYING");gtk_widget_add_css_class(media_title,"heading");gtk_widget_set_halign(media_title,GTK_ALIGN_START);preview=gtk_label_new("Waiting for media or notifications");gtk_label_set_wrap(GTK_LABEL(preview),TRUE);gtk_label_set_xalign(GTK_LABEL(preview),0);gtk_label_set_yalign(GTK_LABEL(preview),0);gtk_widget_add_css_class(preview,"title-2");gtk_widget_set_vexpand(preview,TRUE);GtkWidget*media_hint=gtk_label_new("Playback and notification content is mirrored to the selected OLED scenes.");gtk_label_set_wrap(GTK_LABEL(media_hint),TRUE);gtk_label_set_xalign(GTK_LABEL(media_hint),0);gtk_widget_add_css_class(media_hint,"dim-label");gtk_box_append(GTK_BOX(media_card),media_title);gtk_box_append(GTK_BOX(media_card),preview);gtk_box_append(GTK_BOX(media_card),media_hint);gtk_box_append(GTK_BOX(cards),device_card);gtk_box_append(GTK_BOX(cards),media_card);gtk_box_append(GTK_BOX(root),cards);
    GtkWidget*actions=gtk_box_new(GTK_ORIENTATION_HORIZONTAL,9);GtkWidget*find=gtk_button_new_with_label("Reconnect displays");g_signal_connect_swapped(find,"clicked",G_CALLBACK(+[](App*a){a->connect_devices();}),this);gtk_box_append(GTK_BOX(actions),find);GtkWidget*skip=gtk_button_new_with_label("Skip notification");g_signal_connect_swapped(skip,"clicked",G_CALLBACK(+[](App*a){a->skip_notice();}),this);gtk_box_append(GTK_BOX(actions),skip);GtkWidget*spacer=gtk_box_new(GTK_ORIENTATION_HORIZONTAL,0);gtk_widget_set_hexpand(spacer,TRUE);gtk_box_append(GTK_BOX(actions),spacer);GtkWidget*settings_btn=gtk_button_new_with_label("Settings");g_signal_connect_swapped(settings_btn,"clicked",G_CALLBACK(+[](App*a){a->show_settings();}),this);gtk_box_append(GTK_BOX(actions),settings_btn);GtkWidget*layout_btn=gtk_button_new_with_label("Visual OLED Layout");gtk_widget_add_css_class(layout_btn,"suggested-action");g_signal_connect_swapped(layout_btn,"clicked",G_CALLBACK(+[](App*a){a->show_layout_editor();}),this);gtk_box_append(GTK_BOX(actions),layout_btn);gtk_box_append(GTK_BOX(root),actions);
    gtk_window_set_child(GTK_WINDOW(window),root);if(!app_held){g_application_hold(G_APPLICATION(app));app_held=true;}setup_tray();if(!start_hidden)gtk_window_present(GTK_WINDOW(window));connect_devices();setup_power_events();start_workers();g_timeout_add(250,+[](gpointer p)->gboolean{return static_cast<App*>(p)->tick()?G_SOURCE_CONTINUE:G_SOURCE_REMOVE;},this);
}

void App::start_workers(){std::thread([this]{media_poll();}).detach();std::thread([this]{notice_worker();}).detach();std::thread([this]{ipc_worker();}).detach();}

void App::media_poll(){while(true){auto result=command_output("playerctl metadata --format '{{status}}|{{title}}|{{artist}}|{{position}}|{{mpris:length}}' 2>/dev/null");if(result){std::stringstream ss(*result);std::string s,t,a,pos,dur;std::getline(ss,s,'|');std::getline(ss,t,'|');std::getline(ss,a,'|');std::getline(ss,pos,'|');std::getline(ss,dur,'|');g_idle_add(+[](gpointer p)->gboolean{auto*tuple=static_cast<std::tuple<App*,std::string,std::string,std::string,std::string,std::string>*>(p);auto*a=std::get<0>(*tuple);auto st=std::get<1>(*tuple),tt=std::get<2>(*tuple),aa=std::get<3>(*tuple),pp=std::get<4>(*tuple),dd=std::get<5>(*tuple);if(tt!=a->title||aa!=a->artist){a->song_started=Clock::now();a->last_activity=a->song_started;}a->paused=st=="Paused";if(!tt.empty())a->stopped_at=Clock::time_point{};else if(!a->title.empty())a->stopped_at=Clock::now();a->title=tt;a->artist=aa;a->progress.reset();try{long long p=std::stoll(pp),d=std::stoll(dd);if(d>0)a->progress=double(p)/d;}catch(...){}return G_SOURCE_REMOVE;},new std::tuple<App*,std::string,std::string,std::string,std::string,std::string>(this,s,t,a,pos,dur));}else{g_idle_add(+[](gpointer p)->gboolean{auto*a=static_cast<App*>(p);if(!a->title.empty())a->stopped_at=Clock::now();a->title.clear();a->artist.clear();a->progress.reset();return G_SOURCE_REMOVE;},this);}std::this_thread::sleep_for(1s);}}

static std::string dbus_unescape(const std::string&s){std::string o;for(size_t i=0;i<s.size();++i){if(s[i]=='\\'&&i+1<s.size()){char c=s[++i];switch(c){case 'n':o+='\n';break;case 'r':o+='\r';break;case 't':o+='\t';break;case '"':o+='"';break;case '\\':o+='\\';break;default:o+=c;}}else o+=s[i];}return o;}
void App::notice_worker(){FILE*f=popen("dbus-monitor --session \"type='method_call',interface='org.freedesktop.Notifications',member='Notify'\" 2>/dev/null","r");if(!f)return;char*line=nullptr;size_t n=0;std::vector<std::string> block;std::regex sr(R"(\bstring \"((?:\\.|[^\"\\])*)\")");auto consume=[&]{if(block.empty()||block[0].find("member=Notify")==std::string::npos)return;std::string all;for(auto&l:block)all+=l;std::vector<std::string> values;for(std::sregex_iterator i(all.begin(),all.end(),sr),e;i!=e;++i)values.push_back(dbus_unescape((*i)[1]));if(values.size()<5)return;Notice no{values[0],values[3],values[4]};g_idle_add(+[](gpointer p)->gboolean{auto*pair=static_cast<std::pair<App*,Notice>*>(p);pair->first->accept_notice(std::move(pair->second));delete pair;return G_SOURCE_REMOVE;},new std::pair<App*,Notice>(this,std::move(no)));};while(getline(&line,&n,f)>0){std::string l(line);if(l.rfind("method call",0)==0){consume();block.clear();}if(!block.empty()||l.rfind("method call",0)==0)block.push_back(std::move(l));}consume();free(line);pclose(f);}

static std::string cpp_socket_path(){const char*r=std::getenv("XDG_RUNTIME_DIR");return std::string(r?r:"/tmp")+"/steel-oled-companion-cpp.sock";}
void App::ipc_worker(){int fd=socket(AF_UNIX,SOCK_DGRAM,0);if(fd<0)return;std::string path=cpp_socket_path();unlink(path.c_str());sockaddr_un addr{};addr.sun_family=AF_UNIX;std::snprintf(addr.sun_path,sizeof addr.sun_path,"%s",path.c_str());if(bind(fd,reinterpret_cast<sockaddr*>(&addr),sizeof addr)<0){close(fd);return;}chmod(path.c_str(),0600);char buf[64];int n=0;while((n=recv(fd,buf,sizeof buf,0))>0){if(std::string(buf,buf+n)=="skip-notification")g_idle_add(+[](gpointer p)->gboolean{static_cast<App*>(p)->skip_notice();return G_SOURCE_REMOVE;},this);}close(fd);unlink(path.c_str());}

void App::draw_devices(){const auto now=Clock::now();bool music=!title.empty()&&(stopped_at==Clock::time_point{}||now-stopped_at<std::chrono::seconds(settings.music_stop));
    if(current_notice&&now>=notice_until){current_notice.reset();if(!notices.empty()){current_notice=notices.front();notices.erase(notices.begin());notice_started=Clock::now();keyboard_notice_until=notice_started+std::chrono::seconds(settings.keyboard_notice_min);dock_notice_until=notice_started+std::chrono::seconds(settings.dock_notice_min);notice_until=std::max(keyboard_notice_until,dock_notice_until);}}
    std::optional<Notice> note=current_notice;std::string preview_text=music?"♪ "+title+" — "+(artist.empty()?"Unknown artist":artist):note?note->app+": "+note->summary:"Idle · OLED clock";set_label(preview,preview_text);
    auto [sx,sy]=keyboard_retention_shift();
    std::lock_guard<std::mutex> lock(hid_mutex);
    if(now-last_battery_poll>=60s){last_battery_poll=now;auto it=devices.find(DOCK_PID);if(it!=devices.end()&&it->second.handle){auto&d=it->second;auto request=[&](unsigned char command)->std::vector<unsigned char>{if(d.output_len<3||d.input_len<2)return{};std::vector<unsigned char>out(d.output_len,0);out[1]=command;out[2]=0xAA;if(hid_send_output_report(d.handle,out.data(),out.size())<0)return{};std::vector<unsigned char>in(std::max(32,d.input_len));int n=hid_read_timeout(d.handle,in.data(),in.size(),500);if(n<=0)return{};in.resize(n);return in;};auto status=request(0x41);if(!status.empty()){size_t off=status.size()>1&&status[0]==0&&(status[1]==0x02||status[1]==0x04)?1:0;if(status[off]==0x02){headset_offline=true;battery.reset();}else if(status[off]==0x04){headset_offline=false;auto b=request(0x40);if(off<b.size()&&b[off]<=4)battery=int(b[off]);}}}}
    for(auto&[pid,d]:devices){std::string dev=pid==APEX_PID?"Keyboard":"Dock";bool notice_on=note&&(dev=="Keyboard"?settings.show_keyboard_notices&&now<keyboard_notice_until:settings.show_dock_notices&&now<dock_notice_until);bool show_music=music&&(dev=="Keyboard"||settings.show_dock_music);std::string sc=notice_on?"Notification":show_music?"Music":"Idle";
        auto elems=scene(dev,sc);if(dev=="Keyboard"&&sc=="Music"&&!settings.show_keyboard_battery_music)elems.erase(std::remove_if(elems.begin(),elems.end(),[](auto&e){return e.id=="Battery";}),elems.end());if(dev=="Dock"&&sc=="Music"&&settings.hide_dock_battery_music)elems.erase(std::remove_if(elems.begin(),elems.end(),[](auto&e){return e.id=="Battery";}),elems.end());if(dev=="Dock"&&sc=="Notification"&&settings.hide_dock_battery_notice)elems.erase(std::remove_if(elems.begin(),elems.end(),[](auto&e){return e.id=="Battery";}),elems.end());
        std::map<std::string,std::string> text;std::optional<double> prog;std::optional<int> bars;
        if(note){text["Sender"]=(note->summary.empty()?note->app:note->summary)+":";text["Message"]=note->body;text["App"]=note->app;}
        if(music){text["Title"]=title;text["Artist"]=paused?"PAUSED · "+(artist.empty()?"Unknown artist":artist):(artist.empty()?"Unknown artist":artist);prog=progress;}
        if(sc=="Idle"&&battery)bars=battery;if(sc=="Music"&&dev=="Dock"&&!settings.hide_dock_battery_music&&battery)bars=battery;if(sc=="Music"&&dev=="Keyboard"&&settings.show_keyboard_battery_music&&battery)bars=battery;
        if(dev=="Dock"&&sc=="Notification"&&!settings.hide_dock_battery_notice&&battery)bars=battery;
        auto start=sc=="Notification"?notice_started:song_started;int speed=sc=="Notification"?settings.notification_speed:settings.song_speed;
        int dx=pid==APEX_PID?sx:0,dy=pid==APEX_PID?sy:0;
        auto bits=render_frame(d.height,elems,text,sc=="Music"?prog:std::optional<double>{},bars,dx,dy,speed,start);
        if(settings.idle_blank>0&&!music&&!note&&now-last_activity>=std::chrono::minutes(settings.idle_blank))std::fill(bits.begin(),bits.end(),0);
        std::vector<unsigned char> report(d.feature_len);if(report.size()<2+bits.size())continue;report[0]=0;report[1]=pid==APEX_PID?0x61:0xD2;std::copy(bits.begin(),bits.end(),report.begin()+2);
        int rc=hid_send_feature_report(d.handle,report.data(),report.size());if(rc<0){const wchar_t*e=hid_error(d.handle);std::wstring ws=e?e:L"HID write failed";std::string err(ws.begin(),ws.end());set_label(mode_label,err);}
    }
}

#if 0
void App::show_settings(){GtkWidget*d=gtk_window_new();gtk_window_set_title(GTK_WINDOW(d),"Steel OLED Settings");gtk_window_set_transient_for(GTK_WINDOW(d),GTK_WINDOW(window));gtk_window_set_modal(GTK_WINDOW(d),TRUE);gtk_window_set_default_size(GTK_WINDOW(d),560,640);GtkWidget*scroll=gtk_scrolled_window_new();GtkWidget*box=gtk_box_new(GTK_ORIENTATION_VERTICAL,6);gtk_widget_set_margin_top(box,14);gtk_widget_set_margin_bottom(box,14);gtk_widget_set_margin_start(box,14);gtk_widget_set_margin_end(box,14);
    auto check=[&](const char*label,bool*value){GtkWidget*w=gtk_check_button_new_with_label(label);gtk_check_button_set_active(GTK_CHECK_BUTTON(w),*value);g_signal_connect(w,"toggled",G_CALLBACK(+[](GtkCheckButton*b,gpointer p){*static_cast<bool*>(p)=gtk_check_button_get_active(b);}),value);gtk_box_append(GTK_BOX(box),w);};
    auto spin=[&](const char*label,int*value,int lo,int hi){GtkWidget*r=gtk_box_new(GTK_ORIENTATION_HORIZONTAL,8);GtkWidget*l=gtk_label_new(label);gtk_widget_set_hexpand(l,TRUE);gtk_widget_set_halign(l,GTK_ALIGN_START);GtkWidget*w=gtk_spin_button_new_with_range(lo,hi,1);gtk_spin_button_set_value(GTK_SPIN_BUTTON(w),*value);g_signal_connect(w,"value-changed",G_CALLBACK(+[](GtkSpinButton*b,gpointer p){*static_cast<int*>(p)=gtk_spin_button_get_value_as_int(b);}),value);gtk_box_append(GTK_BOX(r),l);gtk_box_append(GTK_BOX(r),w);gtk_box_append(GTK_BOX(box),r);};
    check("Notifications on Apex 7",&settings.show_keyboard_notices);check("Notifications on Arctis dock",&settings.show_dock_notices);check("Now playing on Arctis dock",&settings.show_dock_music);check("Hide dock battery during music",&settings.hide_dock_battery_music);check("Hide dock battery during notifications",&settings.hide_dock_battery_notice);check("Show battery on Apex during music",&settings.show_keyboard_battery_music);
    spin("Track scroll speed",&settings.song_speed,1,40);spin("Notification scroll speed",&settings.notification_speed,1,40);spin("Idle blank minutes",&settings.idle_blank,0,60);spin("Music stop delay",&settings.music_stop,0,60);spin("Keyboard notification minimum",&settings.keyboard_notice_min,3,60);spin("Dock notification minimum",&settings.dock_notice_min,2,30);spin("Dock battery width",&settings.battery_w,8,48);spin("Dock battery height",&settings.battery_h,4,24);spin("Dock battery top",&settings.battery_y,0,44);spin("Keyboard battery width",&settings.keyboard_battery_w,8,48);spin("Keyboard battery height",&settings.keyboard_battery_h,4,24);spin("Keyboard battery left",&settings.keyboard_battery_x,0,120);spin("Keyboard battery top",&settings.keyboard_battery_y,0,36);
    GtkWidget*apps=gtk_entry_new();gtk_entry_set_placeholder_text(GTK_ENTRY(apps),"Ignored apps, comma separated");std::string joined;for(auto&f:settings.ignored){if(!joined.empty())joined+=", ";joined+=f;}gtk_editable_set_text(GTK_EDITABLE(apps),joined.c_str());gtk_box_append(GTK_BOX(box),apps);
    GtkWidget*save=gtk_button_new_with_label("Save settings");g_signal_connect(save,"clicked",G_CALLBACK(+[](GtkButton*b,gpointer p){auto*pair=static_cast<std::pair<App*,GtkWidget*>*>(p);App*a=pair->first;std::string v=gtk_editable_get_text(GTK_EDITABLE(pair->second));a->settings.ignored.clear();std::stringstream ss(v);std::string item;while(std::getline(ss,item,',')){auto f=item.find_first_not_of(" \t");if(f!=std::string::npos)a->settings.ignored.push_back(item.substr(f));}save_settings(a->settings);gtk_widget_set_visible(gtk_widget_get_ancestor(GTK_WIDGET(b),GTK_TYPE_WINDOW),FALSE);delete pair;}),new std::pair<App*,GtkWidget*>(this,apps));gtk_box_append(GTK_BOX(box),save);gtk_scrolled_window_set_child(GTK_SCROLLED_WINDOW(scroll),box);gtk_window_set_child(GTK_WINDOW(d),scroll);gtk_window_present(GTK_WINDOW(d));}

void App::show_layout_editor(){GtkWidget*d=gtk_window_new();gtk_window_set_title(GTK_WINDOW(d),"OLED layout");gtk_window_set_transient_for(GTK_WINDOW(d),GTK_WINDOW(window));gtk_window_set_modal(GTK_WINDOW(d),TRUE);gtk_window_set_default_size(GTK_WINDOW(d),900,650);GtkWidget*root=gtk_box_new(GTK_ORIENTATION_VERTICAL,6);GtkWidget*selectors=gtk_box_new(GTK_ORIENTATION_HORIZONTAL,8);GtkWidget*dev=gtk_combo_box_text_new();gtk_combo_box_text_append_text(GTK_COMBO_BOX_TEXT(dev),"Keyboard");gtk_combo_box_text_append_text(GTK_COMBO_BOX_TEXT(dev),"Dock");gtk_combo_box_set_active(GTK_COMBO_BOX(dev),0);GtkWidget*scene=gtk_combo_box_text_new();for(auto*s:{"Idle","Music","Notification"})gtk_combo_box_text_append_text(GTK_COMBO_BOX_TEXT(scene),s);gtk_combo_box_set_active(GTK_COMBO_BOX(scene),0);gtk_box_append(GTK_BOX(selectors),dev);gtk_box_append(GTK_BOX(selectors),scene);gtk_box_append(GTK_BOX(root),selectors);GtkWidget*list=gtk_box_new(GTK_ORIENTATION_VERTICAL,4);GtkWidget*scr=gtk_scrolled_window_new();gtk_scrolled_window_set_child(GTK_SCROLLED_WINDOW(scr),list);gtk_widget_set_vexpand(scr,TRUE);gtk_box_append(GTK_BOX(root),scr);
    auto*ctx=new std::tuple<App*,GtkWidget*,GtkWidget*,GtkWidget*,GtkWidget*>(this,dev,scene,list,d);
    auto reload=+[](gpointer p)->gboolean{auto*t=static_cast<std::tuple<App*,GtkWidget*,GtkWidget*,GtkWidget*,GtkWidget*>*>(p);App*a=std::get<0>(*t);GtkWidget*dv=std::get<1>(*t),*sc=std::get<2>(*t),*list=std::get<3>(*t);while(GtkWidget*c=gtk_widget_get_first_child(list))gtk_box_remove(GTK_BOX(list),c);const char*ds=gtk_combo_box_text_get_active_text(GTK_COMBO_BOX_TEXT(dv));const char*ss=gtk_combo_box_text_get_active_text(GTK_COMBO_BOX_TEXT(sc));std::string device=ds?ds:"Keyboard",scene=ss?ss:"Idle";for(size_t ix=0;ix<a->settings.elements.size();++ix){auto&e=a->settings.elements[ix];if(e.device!=device||e.scene!=scene)continue;GtkWidget*r=gtk_box_new(GTK_ORIENTATION_HORIZONTAL,3);GtkWidget*l=gtk_label_new(e.id.c_str());gtk_widget_set_size_request(l,95,-1);gtk_box_append(GTK_BOX(r),l);for(auto pair:{std::pair<const char*,int*>({"X",&e.x}),{"Y",&e.y},{"W",&e.width},{"H",&e.height}}){GtkWidget*w=gtk_spin_button_new_with_range(0,pair.first[0]=='W'?128:pair.first[0]=='H'?48:127,1);gtk_spin_button_set_value(GTK_SPIN_BUTTON(w),*pair.second);g_signal_connect(w,"value-changed",G_CALLBACK(+[](GtkSpinButton*b,gpointer p){*static_cast<int*>(p)=gtk_spin_button_get_value_as_int(b);}),pair.second);gtk_box_append(GTK_BOX(r),w);}GtkWidget*v=gtk_check_button_new_with_label("Visible");gtk_check_button_set_active(GTK_CHECK_BUTTON(v),e.visible);g_signal_connect(v,"toggled",G_CALLBACK(+[](GtkCheckButton*b,gpointer p){*static_cast<bool*>(p)=gtk_check_button_get_active(b);}),&e.visible);gtk_box_append(GTK_BOX(r),v);GtkWidget*align=gtk_combo_box_text_new();for(auto*x:{"Left","Center","Right"})gtk_combo_box_text_append_text(GTK_COMBO_BOX_TEXT(align),x);gtk_combo_box_set_active(GTK_COMBO_BOX(align),e.alignment=="Center"?1:e.alignment=="Right"?2:0);g_signal_connect(align,"changed",G_CALLBACK(+[](GtkComboBoxText*b,gpointer p){const char*v=gtk_combo_box_text_get_active_text(b);*static_cast<std::string*>(p)=v?v:"Left";}),&e.alignment);gtk_box_append(GTK_BOX(r),align);gtk_box_append(GTK_BOX(list),r);}return G_SOURCE_REMOVE;};
    g_signal_connect(dev,"changed",G_CALLBACK(+[](GtkComboBox*,gpointer p){g_idle_add(+[](gpointer q)->gboolean{auto*t=static_cast<std::tuple<App*,GtkWidget*,GtkWidget*,GtkWidget*,GtkWidget*>*>(q);App*a=std::get<0>(*t);GtkWidget*list=std::get<3>(*t);while(GtkWidget*c=gtk_widget_get_first_child(list))gtk_box_remove(GTK_BOX(list),c);const char*ds=gtk_combo_box_text_get_active_text(GTK_COMBO_BOX_TEXT(std::get<1>(*t)));const char*ss=gtk_combo_box_text_get_active_text(GTK_COMBO_BOX_TEXT(std::get<2>(*t)));std::string d=ds?ds:"Keyboard",s=ss?ss:"Idle";for(auto&e:a->settings.elements)if(e.device==d&&e.scene==s){GtkWidget*r=gtk_box_new(GTK_ORIENTATION_HORIZONTAL,3);GtkWidget*l=gtk_label_new(e.id.c_str());gtk_widget_set_size_request(l,95,-1);gtk_box_append(GTK_BOX(r),l);for(auto pair:{std::pair<const char*,int*>({"X",&e.x}),{"Y",&e.y},{"W",&e.width},{"H",&e.height}}){GtkWidget*w=gtk_spin_button_new_with_range(0,pair.first[0]=='W'?128:pair.first[0]=='H'?48:127,1);gtk_spin_button_set_value(GTK_SPIN_BUTTON(w),*pair.second);g_signal_connect(w,"value-changed",G_CALLBACK(+[](GtkSpinButton*b,gpointer q){*static_cast<int*>(q)=gtk_spin_button_get_value_as_int(b);}),pair.second);gtk_box_append(GTK_BOX(r),w);}GtkWidget*v=gtk_check_button_new_with_label("Visible");gtk_check_button_set_active(GTK_CHECK_BUTTON(v),e.visible);g_signal_connect(v,"toggled",G_CALLBACK(+[](GtkCheckButton*b,gpointer q){*static_cast<bool*>(q)=gtk_check_button_get_active(b);}),&e.visible);gtk_box_append(GTK_BOX(r),v);GtkWidget*al=gtk_combo_box_text_new();for(auto*x:{"Left","Center","Right"})gtk_combo_box_text_append_text(GTK_COMBO_BOX_TEXT(al),x);gtk_combo_box_set_active(GTK_COMBO_BOX(al),e.alignment=="Center"?1:e.alignment=="Right"?2:0);g_signal_connect(al,"changed",G_CALLBACK(+[](GtkComboBoxText*b,gpointer q){const char*v=gtk_combo_box_text_get_active_text(b);*static_cast<std::string*>(q)=v?v:"Left";}),&e.alignment);gtk_box_append(GTK_BOX(r),al);gtk_box_append(GTK_BOX(list),r);}return G_SOURCE_REMOVE;},p);}),ctx);
    g_signal_connect(scene,"changed",G_CALLBACK(+[](GtkComboBox*,gpointer p){auto*t=static_cast<std::tuple<App*,GtkWidget*,GtkWidget*,GtkWidget*,GtkWidget*>*>(p);GtkWidget*list=std::get<3>(*t);while(GtkWidget*c=gtk_widget_get_first_child(list))gtk_box_remove(GTK_BOX(list),c);App*a=std::get<0>(*t);const char*d=gtk_combo_box_text_get_active_text(GTK_COMBO_BOX_TEXT(std::get<1>(*t))),*s=gtk_combo_box_text_get_active_text(GTK_COMBO_BOX_TEXT(std::get<2>(*t)));for(auto&e:a->settings.elements)if(e.device==(d?d:"Keyboard")&&e.scene==(s?s:"Idle")){GtkWidget*r=gtk_box_new(GTK_ORIENTATION_HORIZONTAL,3);GtkWidget*l=gtk_label_new(e.id.c_str());gtk_widget_set_size_request(l,95,-1);gtk_box_append(GTK_BOX(r),l);for(auto pair:{std::pair<const char*,int*>({"X",&e.x}),{"Y",&e.y},{"W",&e.width},{"H",&e.height}}){GtkWidget*w=gtk_spin_button_new_with_range(0,pair.first[0]=='W'?128:pair.first[0]=='H'?48:127,1);gtk_spin_button_set_value(GTK_SPIN_BUTTON(w),*pair.second);g_signal_connect(w,"value-changed",G_CALLBACK(+[](GtkSpinButton*b,gpointer q){*static_cast<int*>(q)=gtk_spin_button_get_value_as_int(b);}),pair.second);gtk_box_append(GTK_BOX(r),w);}GtkWidget*v=gtk_check_button_new_with_label("Visible");gtk_check_button_set_active(GTK_CHECK_BUTTON(v),e.visible);g_signal_connect(v,"toggled",G_CALLBACK(+[](GtkCheckButton*b,gpointer q){*static_cast<bool*>(q)=gtk_check_button_get_active(b);}),&e.visible);gtk_box_append(GTK_BOX(r),v);GtkWidget*al=gtk_combo_box_text_new();for(auto*x:{"Left","Center","Right"})gtk_combo_box_text_append_text(GTK_COMBO_BOX_TEXT(al),x);gtk_combo_box_set_active(GTK_COMBO_BOX(al),e.alignment=="Center"?1:e.alignment=="Right"?2:0);g_signal_connect(al,"changed",G_CALLBACK(+[](GtkComboBoxText*b,gpointer q){const char*v=gtk_combo_box_text_get_active_text(b);*static_cast<std::string*>(q)=v?v:"Left";}),&e.alignment);gtk_box_append(GTK_BOX(r),al);gtk_box_append(GTK_BOX(list),r);}}),ctx);
    GtkWidget*save=gtk_button_new_with_label("Save layout");g_signal_connect(save,"clicked",G_CALLBACK(+[](GtkButton*,gpointer p){auto*t=static_cast<std::tuple<App*,GtkWidget*,GtkWidget*,GtkWidget*,GtkWidget*>*>(p);save_settings(std::get<0>(*t)->settings);gtk_window_destroy(GTK_WINDOW(std::get<4>(*t)));delete t;}),ctx);gtk_box_append(GTK_BOX(root),save);gtk_window_set_child(GTK_WINDOW(d),root);gtk_window_present(GTK_WINDOW(d));reload(ctx);
}

#endif

struct SettingsSaveContext { App* app; GtkWidget* window; GtkWidget* apps; };
static void setting_bool_changed(GtkCheckButton* button, gpointer data) { *static_cast<bool*>(data)=gtk_check_button_get_active(button); }
static void setting_int_changed(GtkSpinButton* button, gpointer data) { *static_cast<int*>(data)=gtk_spin_button_get_value_as_int(button); }
static void settings_save_clicked(GtkButton*, gpointer data) {
    auto* c=static_cast<SettingsSaveContext*>(data);
    for(auto& e:c->app->settings.elements) {
        if(e.id=="Battery"&&e.device=="Dock"&&e.scene=="Idle"){e.width=c->app->settings.battery_w;e.height=c->app->settings.battery_h;e.y=c->app->settings.battery_y;}
        if(e.id=="Battery"&&e.device=="Keyboard"&&e.scene=="Music"){e.width=c->app->settings.keyboard_battery_w;e.height=c->app->settings.keyboard_battery_h;e.x=c->app->settings.keyboard_battery_x;e.y=c->app->settings.keyboard_battery_y;}
    }
    c->app->settings.ignored.clear();std::string v=gtk_editable_get_text(GTK_EDITABLE(c->apps));std::stringstream ss(v);std::string item;
    while(std::getline(ss,item,',')){auto first=item.find_first_not_of(" \t");if(first!=std::string::npos)c->app->settings.ignored.push_back(item.substr(first));}
    save_settings(c->app->settings);gtk_window_destroy(GTK_WINDOW(c->window));delete c;
}
static void settings_theme_changed(GtkComboBox*combo,gpointer data){auto*a=static_cast<App*>(data);const char*id=gtk_combo_box_get_active_id(combo);a->settings.gtk_theme_mode=id?id:"System";a->apply_gtk_theme();}

void App::show_settings(){
    GtkWidget*d=gtk_window_new();gtk_window_set_title(GTK_WINDOW(d),"Steel OLED Settings");gtk_window_set_transient_for(GTK_WINDOW(d),GTK_WINDOW(window));gtk_window_set_modal(GTK_WINDOW(d),TRUE);gtk_window_set_default_size(GTK_WINDOW(d),600,650);
    GtkWidget*scroll=gtk_scrolled_window_new();GtkWidget*box=gtk_box_new(GTK_ORIENTATION_VERTICAL,7);gtk_widget_set_margin_top(box,14);gtk_widget_set_margin_bottom(box,14);gtk_widget_set_margin_start(box,14);gtk_widget_set_margin_end(box,14);
    auto check=[&](const char*label,bool*value){GtkWidget*w=gtk_check_button_new_with_label(label);gtk_check_button_set_active(GTK_CHECK_BUTTON(w),*value);g_signal_connect(w,"toggled",G_CALLBACK(setting_bool_changed),value);gtk_box_append(GTK_BOX(box),w);};
    auto spin=[&](const char*label,int*value,int lo,int hi){GtkWidget*r=gtk_box_new(GTK_ORIENTATION_HORIZONTAL,8);GtkWidget*l=gtk_label_new(label);gtk_widget_set_hexpand(l,TRUE);gtk_widget_set_halign(l,GTK_ALIGN_START);GtkWidget*w=gtk_spin_button_new_with_range(lo,hi,1);gtk_spin_button_set_value(GTK_SPIN_BUTTON(w),*value);g_signal_connect(w,"value-changed",G_CALLBACK(setting_int_changed),value);gtk_box_append(GTK_BOX(r),l);gtk_box_append(GTK_BOX(r),w);gtk_box_append(GTK_BOX(box),r);};
    check("Notifications on Apex 7",&settings.show_keyboard_notices);check("Notifications on Arctis dock",&settings.show_dock_notices);check("Now playing on Arctis dock",&settings.show_dock_music);check("Hide dock battery during music",&settings.hide_dock_battery_music);check("Hide dock battery during notifications",&settings.hide_dock_battery_notice);check("Show battery on Apex during music",&settings.show_keyboard_battery_music);
    spin("Track scroll speed",&settings.song_speed,1,40);spin("Notification scroll speed",&settings.notification_speed,1,40);spin("Idle blank minutes",&settings.idle_blank,0,60);spin("Music stop delay",&settings.music_stop,0,60);spin("Keyboard notification minimum",&settings.keyboard_notice_min,3,60);spin("Dock notification minimum",&settings.dock_notice_min,2,30);spin("Dock battery width",&settings.battery_w,8,48);spin("Dock battery height",&settings.battery_h,4,24);spin("Dock battery top",&settings.battery_y,0,44);spin("Keyboard battery width",&settings.keyboard_battery_w,8,48);spin("Keyboard battery height",&settings.keyboard_battery_h,4,24);spin("Keyboard battery left",&settings.keyboard_battery_x,0,120);spin("Keyboard battery top",&settings.keyboard_battery_y,0,36);
    GtkWidget*theme_row=gtk_box_new(GTK_ORIENTATION_HORIZONTAL,8);GtkWidget*theme_label=gtk_label_new("GTK application theme");gtk_widget_set_hexpand(theme_label,TRUE);gtk_widget_set_halign(theme_label,GTK_ALIGN_START);GtkWidget*theme=gtk_combo_box_text_new();gtk_combo_box_text_append(GTK_COMBO_BOX_TEXT(theme),"System","Default (follow desktop)");gtk_combo_box_text_append(GTK_COMBO_BOX_TEXT(theme),"Light","Light GTK variant");gtk_combo_box_text_append(GTK_COMBO_BOX_TEXT(theme),"Dark","Dark GTK variant");gtk_combo_box_set_active_id(GTK_COMBO_BOX(theme),settings.gtk_theme_mode.c_str());g_signal_connect(theme,"changed",G_CALLBACK(settings_theme_changed),this);gtk_box_append(GTK_BOX(theme_row),theme_label);gtk_box_append(GTK_BOX(theme_row),theme);gtk_box_append(GTK_BOX(box),theme_row);
    GtkWidget*apps=gtk_entry_new();gtk_entry_set_placeholder_text(GTK_ENTRY(apps),"Ignored apps, comma separated");std::string joined;for(auto&f:settings.ignored){if(!joined.empty())joined+=", ";joined+=f;}gtk_editable_set_text(GTK_EDITABLE(apps),joined.c_str());gtk_box_append(GTK_BOX(box),apps);
    GtkWidget*save=gtk_button_new_with_label("Save settings");auto*ctx=new SettingsSaveContext{this,d,apps};g_signal_connect(save,"clicked",G_CALLBACK(settings_save_clicked),ctx);gtk_box_append(GTK_BOX(box),save);gtk_scrolled_window_set_child(GTK_SCROLLED_WINDOW(scroll),box);gtk_window_set_child(GTK_WINDOW(d),scroll);gtk_window_present(GTK_WINDOW(d));
}

struct LayoutContext {
    App* app;
    Settings draft;
    GtkWidget* device;
    GtkWidget* scene;
    GtkWidget* preview;
    GtkWidget* guides;
    GtkWidget* item_list;
    GtkWidget* add_type;
    GtkWidget* width;
    GtkWidget* height;
    GtkWidget* alignment;
    GtkWidget* position;
    GtkWidget* window;
    int selected=-1;
    int start_x=0,start_y=0,start_w=0,start_h=0,resize_mode=0;
    guint redraw_timer=0;
    bool syncing=false;
};
struct LayoutCheckRef { LayoutContext* context; int item_index; };

static std::string layout_active(GtkWidget*w){gchar*v=gtk_combo_box_text_get_active_text(GTK_COMBO_BOX_TEXT(w));std::string s=v?v:"";g_free(v);return s;}
static std::vector<size_t> layout_indices(LayoutContext*c){std::vector<size_t> out;auto d=layout_active(c->device),s=layout_active(c->scene);for(size_t i=0;i<c->draft.elements.size();++i){auto&e=c->draft.elements[i];if(e.device==d&&e.scene==s)out.push_back(i);}return out;}
static int layout_frame_h(LayoutContext*c){return layout_active(c->device)=="Dock"?48:40;}
static Element layout_make_element(const std::string&d,const std::string&s,const std::string&id){
    int x=3,y=3,w=122,h=18;
    if(d=="Keyboard"&&s=="Idle"&&id=="Clock"){x=3;y=3;w=122;h=17;}
    else if(d=="Keyboard"&&s=="Idle"&&id=="Date"){x=3;y=27;w=122;h=11;}
    else if(d=="Keyboard"&&s=="Idle"&&id=="Divider"){x=3;y=23;w=122;h=1;}
    else if(d=="Keyboard"&&s=="Music"&&id=="Clock"){x=3;y=3;w=100;h=17;}
    else if(d=="Keyboard"&&s=="Music"&&id=="Date"){x=3;y=27;w=122;h=11;}
    else if(d=="Keyboard"&&s=="Music"&&id=="Divider"){x=3;y=23;w=122;h=1;}
    else if(d=="Keyboard"&&s=="Music"&&id=="Battery"){x=107;y=2;w=18;h=8;}
    else if(d=="Keyboard"&&s=="Notification"&&id=="Sender"){x=3;y=3;w=122;h=17;}
    else if(d=="Keyboard"&&s=="Notification"&&id=="Message"){x=3;y=27;w=122;h=11;}
    else if(d=="Keyboard"&&s=="Notification"&&id=="Divider"){x=3;y=23;w=122;h=1;}
    else if(d=="Dock"&&s=="Idle"&&id=="Clock"){x=30;y=5;w=95;h=19;}
    else if(d=="Dock"&&s=="Idle"&&id=="Date"){x=3;y=32;w=122;h=13;}
    else if(d=="Dock"&&s=="Idle"&&id=="Divider"){x=3;y=27;w=122;h=1;}
    else if(d=="Dock"&&s=="Idle"&&id=="Battery"){x=3;y=9;w=24;h=11;}
    else if(d=="Dock"&&s=="Music"&&id=="Title"){x=3;y=5;w=122;h=19;}
    else if(d=="Dock"&&s=="Music"&&id=="Artist"){x=3;y=32;w=122;h=13;}
    else if(d=="Dock"&&s=="Music"&&id=="Progress"){x=4;y=42;w=120;h=4;}
    else if(d=="Dock"&&s=="Notification"&&id=="Sender"){x=3;y=5;w=122;h=19;}
    else if(d=="Dock"&&s=="Notification"&&id=="App"){x=3;y=32;w=122;h=13;}
    else if(id=="Battery"){x=d=="Dock"?3:107;y=d=="Dock"?9:2;w=d=="Dock"?24:18;h=d=="Dock"?11:8;}
    else if(id=="Divider"){x=3;y=d=="Dock"?24:20;w=122;h=1;}
    else if(id=="Progress"){x=4;y=(d=="Dock"?42:34);w=120;h=4;}
    else if(id=="Date"||id=="Artist"||id=="Message"||id=="App"){x=3;y=(d=="Dock"?32:24);w=122;h=12;}
    return {d,s,id,"Left",x,y,w,h,true};
}
static void layout_allow_battery(LayoutContext*c,const Element&e){if(e.id!="Battery")return;if(e.device=="Keyboard"&&e.scene=="Music")c->draft.show_keyboard_battery_music=true;if(e.device=="Dock"&&e.scene=="Music")c->draft.hide_dock_battery_music=false;if(e.device=="Dock"&&e.scene=="Notification")c->draft.hide_dock_battery_notice=false;}
static int layout_snap(int value,int size,int max){value=std::clamp(value,0,max-std::min(size,max));if(std::abs(value)<=1)return 0;if(std::abs(value+size-max)<=1)return max-size;int center=(max-size)/2;if(std::abs(value-center)<=1)return center;return value;}
static void layout_update_selection(LayoutContext*c){
    auto ids=layout_indices(c);c->syncing=true;
    GtkListBoxRow*row=c->selected>=0&&c->selected<int(ids.size())?gtk_list_box_get_row_at_index(GTK_LIST_BOX(c->item_list),c->selected):nullptr;
    gtk_list_box_select_row(GTK_LIST_BOX(c->item_list),row);
    bool active=c->selected>=0&&c->selected<int(ids.size());
    for(GtkWidget*w:{c->width,c->height,c->alignment})gtk_widget_set_sensitive(w,active);
    gtk_widget_set_sensitive(c->position,TRUE);
    gtk_spin_button_set_range(GTK_SPIN_BUTTON(c->height),1,layout_frame_h(c));
    if(active){
        auto&e=c->draft.elements[ids[c->selected]];
        e.width=std::clamp(e.width,1,128);e.height=std::clamp(e.height,1,layout_frame_h(c));
        e.x=std::clamp(e.x,0,128-e.width);e.y=std::clamp(e.y,0,layout_frame_h(c)-e.height);
        char text[128];std::snprintf(text,sizeof text,"X %d    Y %d    Width %d    Height %d",e.x,e.y,e.width,e.height);gtk_label_set_text(GTK_LABEL(c->position),text);
        gtk_spin_button_set_value(GTK_SPIN_BUTTON(c->width),e.width);gtk_spin_button_set_value(GTK_SPIN_BUTTON(c->height),e.height);
        gtk_combo_box_set_active(GTK_COMBO_BOX(c->alignment),e.alignment=="Center"?1:e.alignment=="Right"?2:0);
    }else gtk_label_set_text(GTK_LABEL(c->position),"Select or drag an item to adjust its position.");
    c->syncing=false;gtk_widget_queue_draw(c->preview);
}
static void layout_check_toggled(GtkCheckButton*b,gpointer data){auto*r=static_cast<LayoutCheckRef*>(data);auto*c=r->context;if(c->syncing)return;auto ids=layout_indices(c);if(r->item_index<0||r->item_index>=int(ids.size()))return;auto&e=c->draft.elements[ids[r->item_index]];e.visible=gtk_check_button_get_active(b);if(e.visible)layout_allow_battery(c,e);c->selected=r->item_index;layout_update_selection(c);}
static void layout_check_ref_free(gpointer p,GClosure*){delete static_cast<LayoutCheckRef*>(p);}
static void layout_row_selected(GtkListBox*,GtkListBoxRow*row,gpointer data){auto*c=static_cast<LayoutContext*>(data);if(c->syncing)return;c->selected=row?gtk_list_box_row_get_index(row):-1;layout_update_selection(c);}
static void layout_refresh(LayoutContext*c){
    c->syncing=true;
    while(GtkWidget*row=gtk_widget_get_first_child(c->item_list))gtk_list_box_remove(GTK_LIST_BOX(c->item_list),row);
    auto ids=layout_indices(c);
    for(size_t j=0;j<ids.size();++j){auto&e=c->draft.elements[ids[j]];GtkWidget*check=gtk_check_button_new_with_label(e.id.c_str());gtk_check_button_set_active(GTK_CHECK_BUTTON(check),e.visible);auto*ref=new LayoutCheckRef{c,int(j)};g_signal_connect_data(check,"toggled",G_CALLBACK(layout_check_toggled),ref,layout_check_ref_free,G_CONNECT_DEFAULT);gtk_list_box_insert(GTK_LIST_BOX(c->item_list),check,-1);}
    c->syncing=false;
    if(c->selected>=int(ids.size()))c->selected=-1;
    layout_update_selection(c);
}
static void layout_scope_changed(GtkComboBox*,gpointer data){auto*c=static_cast<LayoutContext*>(data);c->selected=-1;layout_refresh(c);}
static void layout_list_selected(GtkListBox*,GtkListBoxRow*row,gpointer data){layout_row_selected(nullptr,row,data);}
static void layout_canvas_draw(GtkDrawingArea*area,cairo_t*cr,int width,int height,gpointer data){
    auto*c=static_cast<LayoutContext*>(data);int fh=layout_frame_h(c);
    const auto [shift_x,shift_y]=layout_active(c->device)=="Keyboard"?keyboard_retention_shift():std::pair<int,int>{0,0};
    const auto now=std::time(nullptr);std::tm tm{};localtime_r(&now,&tm);char clockbuf[16],datebuf[64];strftime(clockbuf,sizeof clockbuf,"%H:%M",&tm);strftime(datebuf,sizeof datebuf,"%a  %d %b %Y",&tm);
    double scale=std::min((width-26.0)/128.0,(height-26.0)/fh);scale=std::max(.25,scale);
    double ox=(width-128*scale)/2,oy=(height-fh*scale)/2;
    gtk_render_background(gtk_widget_get_style_context(GTK_WIDGET(area)),cr,0,0,width,height);
    cairo_set_source_rgb(cr,0,0,0);cairo_rectangle(cr,ox,oy,128*scale,fh*scale);cairo_fill(cr);
    cairo_set_source_rgba(cr,.49,.51,.55,.85);cairo_set_line_width(cr,1);cairo_rectangle(cr,ox+.5,oy+.5,128*scale-1,fh*scale-1);cairo_stroke(cr);
    bool guides=gtk_check_button_get_active(GTK_CHECK_BUTTON(c->guides));
    cairo_save(cr);cairo_translate(cr,ox,oy);cairo_scale(cr,scale,scale);
    if(guides){
        for(int gx=8;gx<128;gx+=8){cairo_set_source_rgba(cr,.37,.42,.48,.35);cairo_move_to(cr,gx,0);cairo_line_to(cr,gx,fh);}
        for(int gy=8;gy<fh;gy+=8){cairo_set_source_rgba(cr,.37,.42,.48,.35);cairo_move_to(cr,0,gy);cairo_line_to(cr,128,gy);}cairo_stroke(cr);
        GdkRGBA accent{.28,.52,.86,1};auto*style=gtk_widget_get_style_context(GTK_WIDGET(area));if(!gtk_style_context_lookup_color(style,"theme_selected_bg_color",&accent))gtk_style_context_lookup_color(style,"accent_color",&accent);
        cairo_set_source_rgba(cr,accent.red,accent.green,accent.blue,.42);cairo_set_line_width(cr,1.0/scale);
        cairo_move_to(cr,64,0);cairo_line_to(cr,64,fh);cairo_move_to(cr,0,fh/2.0);cairo_line_to(cr,128,fh/2.0);cairo_stroke(cr);
        cairo_set_source_rgba(cr,.55,.59,.64,.45);cairo_rectangle(cr,1.5,1.5,125,fh-3);cairo_stroke(cr);
    }
    auto ids=layout_indices(c);auto&s=c->draft;
    for(size_t j=0;j<ids.size();++j){
        auto&e=s.elements[ids[j]];if(!e.visible&&int(j)!=c->selected)continue;
        const int x=e.x+shift_x,y=e.y+shift_y;
        bool selected=int(j)==c->selected;cairo_save(cr);cairo_rectangle(cr,x,y,e.width,e.height);cairo_clip(cr);
        cairo_set_source_rgb(cr,0,0,0);cairo_rectangle(cr,x,y,e.width,e.height);cairo_fill(cr);
        std::string text=e.id=="Clock"?clockbuf:e.id=="Date"?datebuf:e.id=="Sender"?"KORUPT:":e.id=="Message"?"Example message scrolls here":e.id=="App"?"DISCORD · General":e.id=="Title"?"Song title preview":e.id=="Artist"?"Artist name":"";
        if(e.id=="Divider"){cairo_set_source_rgb(cr,e.visible?1:.4,e.visible?1:.4,e.visible?1:.4);cairo_set_line_width(cr,1);cairo_move_to(cr,x,y+e.height/2.0);cairo_line_to(cr,x+e.width-1,y+e.height/2.0);cairo_stroke(cr);}
        else if(e.id=="Battery"){auto*icon=battery_surface(3);cairo_save(cr);cairo_translate(cr,x,y);cairo_scale(cr,e.width/32.0,e.height/13.0);cairo_set_source_surface(cr,icon,0,0);cairo_pattern_set_filter(cairo_get_source(cr),CAIRO_FILTER_NEAREST);cairo_rectangle(cr,0,0,32,13);cairo_fill(cr);cairo_restore(cr);cairo_surface_destroy(icon);}
        else if(e.id=="Progress"){int yy=y+e.height/2;cairo_set_source_rgb(cr,.41,.41,.41);cairo_move_to(cr,x,yy);cairo_line_to(cr,x+e.width-1,yy);cairo_stroke(cr);cairo_set_source_rgb(cr,1,1,1);cairo_rectangle(cr,x+e.width*.62-2,yy-2,5,5);cairo_fill(cr);}
        else if(!text.empty()){
            bool large=e.id=="Clock"||e.id=="Sender"||e.id=="Title";int px=layout_active(c->device)=="Keyboard"?(large?12:9):(large?15:9);const char*family=(e.id=="Date"||e.id=="Artist"||e.id=="Message"||e.id=="App")?"Consolas":"Segoe UI";
            PangoLayout*l=pango_cairo_create_layout(cr);PangoFontDescription*f=pango_font_description_new();pango_font_description_set_family(f,family);pango_font_description_set_absolute_size(f,px*PANGO_SCALE);pango_font_description_set_weight(f,large?PANGO_WEIGHT_BOLD:PANGO_WEIGHT_NORMAL);pango_layout_set_font_description(l,f);pango_layout_set_single_paragraph_mode(l,TRUE);pango_layout_set_text(l,text.c_str(),-1);cairo_set_source_rgb(cr,e.visible?1:.4,e.visible?1:.4,e.visible?1:.4);cairo_move_to(cr,x,y);pango_cairo_show_layout(cr,l);pango_font_description_free(f);g_object_unref(l);
        }
        cairo_restore(cr);
        if(selected){
            GdkRGBA accent{.25,.54,.9,1};auto*style=gtk_widget_get_style_context(GTK_WIDGET(area));if(!gtk_style_context_lookup_color(style,"theme_selected_bg_color",&accent))gtk_style_context_lookup_color(style,"accent_color",&accent);
            cairo_set_source_rgba(cr,accent.red,accent.green,accent.blue,1);cairo_set_line_width(cr,.7);cairo_rectangle(cr,x+.35,y+.35,std::max(1.0,double(e.width)-.7),std::max(1.0,double(e.height)-.7));cairo_stroke(cr);
            for(auto q:{std::pair<double,double>{double(x),double(y)},{double(x+e.width/2),double(y)},{double(x+e.width),double(y)},{double(x),double(y+e.height/2)},{double(x+e.width),double(y+e.height/2)},{double(x),double(y+e.height)},{double(x+e.width/2),double(y+e.height)},{double(x+e.width),double(y+e.height)}}){cairo_set_source_rgb(cr,0,0,0);cairo_rectangle(cr,q.first-2.25,q.second-2.25,4.5,4.5);cairo_fill_preserve(cr);cairo_set_source_rgba(cr,accent.red,accent.green,accent.blue,1);cairo_set_line_width(cr,.65);cairo_stroke(cr);}
        }
    }
    cairo_restore(cr);
    cairo_set_source_rgba(cr,.78,.8,.83,.92);cairo_select_font_face(cr,"Sans",CAIRO_FONT_SLANT_NORMAL,CAIRO_FONT_WEIGHT_NORMAL);cairo_set_font_size(cr,11);char caption[128];std::snprintf(caption,sizeof caption,"%s · 128 × %d px · offset %+d,%+d px",layout_active(c->device).c_str(),fh,shift_x,shift_y);cairo_move_to(cr,8,15);cairo_show_text(cr,caption);
}
static int layout_snap_position(int v,int size,int max){v=std::clamp(v,0,max-std::min(size,max));if(std::abs(v)<=1)return 0;if(std::abs(v+size-max)<=1)return max-size;int center=(max-size)/2;if(std::abs(v-center)<=1)return center;return v;}
static void layout_update_selected_from_list(LayoutContext*c){auto ids=layout_indices(c);if(c->selected<0||c->selected>=int(ids.size()))return;auto&e=c->draft.elements[ids[c->selected]];e.width=std::clamp(gtk_spin_button_get_value_as_int(GTK_SPIN_BUTTON(c->width)),1,128);e.height=std::clamp(gtk_spin_button_get_value_as_int(GTK_SPIN_BUTTON(c->height)),1,layout_frame_h(c));e.x=std::clamp(e.x,0,128-e.width);e.y=std::clamp(e.y,0,layout_frame_h(c)-e.height);gchar*a=gtk_combo_box_text_get_active_text(GTK_COMBO_BOX_TEXT(c->alignment));if(a){e.alignment=a;g_free(a);}layout_update_selection(c);}
static void layout_size_changed(GtkSpinButton*,gpointer data){auto*c=static_cast<LayoutContext*>(data);if(c->syncing)return;layout_update_selected_from_list(c);}
static void layout_alignment_changed(GtkComboBox*,gpointer data){auto*c=static_cast<LayoutContext*>(data);if(c->syncing)return;layout_update_selected_from_list(c);}
static void layout_align_left(GtkButton*,gpointer data){auto*c=static_cast<LayoutContext*>(data);auto ids=layout_indices(c);if(c->selected<0||c->selected>=int(ids.size()))return;c->draft.elements[ids[c->selected]].x=0;layout_update_selection(c);}
static void layout_align_center_x(GtkButton*,gpointer data){auto*c=static_cast<LayoutContext*>(data);auto ids=layout_indices(c);if(c->selected<0||c->selected>=int(ids.size()))return;auto&e=c->draft.elements[ids[c->selected]];e.x=(128-e.width)/2;layout_update_selection(c);}
static void layout_align_right(GtkButton*,gpointer data){auto*c=static_cast<LayoutContext*>(data);auto ids=layout_indices(c);if(c->selected<0||c->selected>=int(ids.size()))return;auto&e=c->draft.elements[ids[c->selected]];e.x=128-e.width;layout_update_selection(c);}
static void layout_align_top(GtkButton*,gpointer data){auto*c=static_cast<LayoutContext*>(data);auto ids=layout_indices(c);if(c->selected<0||c->selected>=int(ids.size()))return;c->draft.elements[ids[c->selected]].y=0;layout_update_selection(c);}
static void layout_align_center_y(GtkButton*,gpointer data){auto*c=static_cast<LayoutContext*>(data);auto ids=layout_indices(c);if(c->selected<0||c->selected>=int(ids.size()))return;auto&e=c->draft.elements[ids[c->selected]];e.y=(layout_frame_h(c)-e.height)/2;layout_update_selection(c);}
static void layout_align_bottom(GtkButton*,gpointer data){auto*c=static_cast<LayoutContext*>(data);auto ids=layout_indices(c);if(c->selected<0||c->selected>=int(ids.size()))return;auto&e=c->draft.elements[ids[c->selected]];e.y=layout_frame_h(c)-e.height;layout_update_selection(c);}
static void layout_canvas_pressed(GtkGestureClick*,int,double px,double py,gpointer data){
    auto*c=static_cast<LayoutContext*>(data);int fh=layout_frame_h(c),width=gtk_widget_get_width(c->preview),height=gtk_widget_get_height(c->preview);double scale=std::min((width-26.0)/128.0,(height-26.0)/fh);scale=std::max(.25,scale);double ox=(width-128*scale)/2,oy=(height-fh*scale)/2;int x=int((px-ox)/scale),y=int((py-oy)/scale);auto [sx,sy]=layout_active(c->device)=="Keyboard"?keyboard_retention_shift():std::pair<int,int>{0,0};auto ids=layout_indices(c);int hit=-1;
    for(int j=int(ids.size())-1;j>=0;--j){auto&e=c->draft.elements[ids[j]];int ex=e.x+sx,ey=e.y+sy;bool inside=x>=ex&&x<=ex+e.width&&y>=ey&&y<=ey+e.height;bool handle=j==c->selected&&x>=ex-3&&x<=ex+e.width+3&&y>=ey-3&&y<=ey+e.height+3;if((inside||handle)&&(e.visible||j==c->selected)){hit=j;break;}}
    c->selected=hit;c->resize_mode=0;if(hit>=0){auto&e=c->draft.elements[ids[hit]];int ex=e.x+sx,ey=e.y+sy;c->start_x=e.x;c->start_y=e.y;c->start_w=e.width;c->start_h=e.height;int dl=std::abs(x-ex),dr=std::abs(x-(ex+e.width)),dt=std::abs(y-ey),db=std::abs(y-(ey+e.height));if(std::min(dl,dr)<=2)c->resize_mode=dl<dr?1:2;if(std::min(dt,db)<=2)c->resize_mode|=dt<db?4:8;gtk_widget_set_cursor_from_name(c->preview,c->resize_mode?"crosshair":"move");}
    layout_update_selection(c);
}
static void layout_canvas_drag(GtkGestureDrag*,double dx,double dy,gpointer data){
    auto*c=static_cast<LayoutContext*>(data);auto ids=layout_indices(c);if(c->selected<0||c->selected>=int(ids.size()))return;double scale=std::min((gtk_widget_get_width(c->preview)-26.0)/128.0,(gtk_widget_get_height(c->preview)-26.0)/layout_frame_h(c));scale=std::max(.25,scale);int mx=int(std::lround(dx/scale)),my=int(std::lround(dy/scale));auto&e=c->draft.elements[ids[c->selected]];int mode=c->resize_mode;
    if(mode&1){int right=c->start_x+c->start_w;e.x=std::clamp(c->start_x+mx,0,right-1);e.width=right-e.x;}else if(mode&2)e.width=std::clamp(c->start_w+mx,1,128-c->start_x);
    if(mode&4){int bottom=c->start_y+c->start_h;e.y=std::clamp(c->start_y+my,0,bottom-1);e.height=bottom-e.y;}else if(mode&8)e.height=std::clamp(c->start_h+my,1,layout_frame_h(c)-c->start_y);
    if(mode==0){e.x=layout_snap_position(c->start_x+mx,e.width,128);e.y=layout_snap_position(c->start_y+my,e.height,layout_frame_h(c));}
    layout_update_selection(c);
}
static void layout_element_add(GtkButton*,gpointer data){auto*c=static_cast<LayoutContext*>(data);int selected=gtk_combo_box_get_active(GTK_COMBO_BOX(c->add_type));if(selected<0)return;static const char*ids[]={"Clock","Date","Divider","Battery","Sender","Message","App","Title","Artist","Progress"};std::string id=ids[selected],d=layout_active(c->device),s=layout_active(c->scene);auto indices=layout_indices(c);for(size_t j=0;j<indices.size();++j)if(c->draft.elements[indices[j]].id==id){auto&e=c->draft.elements[indices[j]];e.visible=true;layout_allow_battery(c,e);c->selected=int(j);layout_refresh(c);return;}c->draft.elements.push_back(layout_make_element(d,s,id));layout_allow_battery(c,c->draft.elements.back());c->selected=int(indices.size());layout_refresh(c);}
static void layout_element_remove(GtkButton*,gpointer data){auto*c=static_cast<LayoutContext*>(data);auto ids=layout_indices(c);if(c->selected<0||c->selected>=int(ids.size()))return;c->draft.elements[ids[c->selected]].visible=false;layout_refresh(c);}
static void layout_restore_defaults(GtkButton*,gpointer data){auto*c=static_cast<LayoutContext*>(data);Settings d;default_layout(d);c->draft.elements=std::move(d.elements);c->draft.battery_w=24;c->draft.battery_h=11;c->draft.battery_y=9;c->draft.keyboard_battery_w=18;c->draft.keyboard_battery_h=8;c->draft.keyboard_battery_x=107;c->draft.keyboard_battery_y=2;c->draft.hide_dock_battery_music=true;c->draft.hide_dock_battery_notice=true;c->draft.show_keyboard_battery_music=true;c->selected=-1;layout_refresh(c);}
static void layout_apply(GtkButton*,gpointer data){auto*c=static_cast<LayoutContext*>(data);if(c->redraw_timer){g_source_remove(c->redraw_timer);c->redraw_timer=0;}for(auto&e:c->draft.elements){if(e.id=="Battery"&&e.device=="Dock"&&e.scene=="Idle"){c->draft.battery_w=e.width;c->draft.battery_h=e.height;c->draft.battery_y=e.y;}if(e.id=="Battery"&&e.device=="Keyboard"&&e.scene=="Music"){c->draft.keyboard_battery_w=e.width;c->draft.keyboard_battery_h=e.height;c->draft.keyboard_battery_x=e.x;c->draft.keyboard_battery_y=e.y;}}c->app->settings=std::move(c->draft);save_settings(c->app->settings);g_signal_handlers_disconnect_by_data(G_OBJECT(c->window),c);gtk_window_destroy(GTK_WINDOW(c->window));delete c;}
static void layout_back(GtkButton*,gpointer data){auto*c=static_cast<LayoutContext*>(data);if(c->redraw_timer){g_source_remove(c->redraw_timer);c->redraw_timer=0;}g_signal_handlers_disconnect_by_data(G_OBJECT(c->window),c);gtk_window_destroy(GTK_WINDOW(c->window));delete c;}
static gboolean layout_window_close(GtkWindow*,gpointer data){auto*c=static_cast<LayoutContext*>(data);if(c->redraw_timer){g_source_remove(c->redraw_timer);c->redraw_timer=0;}delete c;return FALSE;}

void App::show_layout_editor(){
    GtkWidget*d=gtk_window_new();gtk_window_set_title(GTK_WINDOW(d),"OLED Layout Designer");gtk_window_set_transient_for(GTK_WINDOW(d),GTK_WINDOW(window));gtk_window_set_modal(GTK_WINDOW(d),TRUE);gtk_window_set_default_size(GTK_WINDOW(d),900,600);
    GtkWidget*root=gtk_box_new(GTK_ORIENTATION_VERTICAL,9);gtk_widget_set_margin_top(root,14);gtk_widget_set_margin_bottom(root,12);gtk_widget_set_margin_start(root,16);gtk_widget_set_margin_end(root,16);
    GtkWidget*selectors=gtk_box_new(GTK_ORIENTATION_HORIZONTAL,8);gtk_box_append(GTK_BOX(selectors),gtk_label_new("Display"));GtkWidget*dev=gtk_combo_box_text_new();for(const char*v:{"Keyboard","Dock"})gtk_combo_box_text_append_text(GTK_COMBO_BOX_TEXT(dev),v);gtk_combo_box_set_active(GTK_COMBO_BOX(dev),0);gtk_box_append(GTK_BOX(selectors),dev);gtk_box_append(GTK_BOX(selectors),gtk_label_new("Screen"));GtkWidget*scene=gtk_combo_box_text_new();for(const char*v:{"Idle","Music","Notification"})gtk_combo_box_text_append_text(GTK_COMBO_BOX_TEXT(scene),v);gtk_combo_box_set_active(GTK_COMBO_BOX(scene),0);gtk_box_append(GTK_BOX(selectors),scene);gtk_box_append(GTK_BOX(root),selectors);
    GtkWidget*body=gtk_box_new(GTK_ORIENTATION_HORIZONTAL,14);GtkWidget*left=gtk_box_new(GTK_ORIENTATION_VERTICAL,6);GtkWidget*guides=gtk_check_button_new_with_label("Alignment guides + 8 px grid");gtk_check_button_set_active(GTK_CHECK_BUTTON(guides),TRUE);GtkWidget*canvas=gtk_drawing_area_new();gtk_widget_set_size_request(canvas,512,280);gtk_widget_set_hexpand(canvas,TRUE);gtk_widget_set_vexpand(canvas,TRUE);GtkWidget*position=gtk_label_new("Select or drag an item to adjust its position.");gtk_label_set_xalign(GTK_LABEL(position),0);GtkWidget*hint=gtk_label_new("Drag items in the preview. Add/remove them per screen. Grid and guides are preview-only.");gtk_label_set_xalign(GTK_LABEL(hint),0);gtk_label_set_wrap(GTK_LABEL(hint),TRUE);gtk_box_append(GTK_BOX(left),guides);gtk_box_append(GTK_BOX(left),canvas);gtk_box_append(GTK_BOX(left),position);gtk_box_append(GTK_BOX(left),hint);
    GtkWidget*right=gtk_box_new(GTK_ORIENTATION_VERTICAL,5);gtk_widget_set_size_request(right,260,-1);GtkWidget*list_scroll=gtk_scrolled_window_new();gtk_scrolled_window_set_min_content_height(GTK_SCROLLED_WINDOW(list_scroll),172);GtkWidget*list=gtk_list_box_new();gtk_list_box_set_selection_mode(GTK_LIST_BOX(list),GTK_SELECTION_SINGLE);gtk_scrolled_window_set_child(GTK_SCROLLED_WINDOW(list_scroll),list);gtk_box_append(GTK_BOX(right),list_scroll);
    GtkWidget*add_label=gtk_label_new("Add element");gtk_widget_set_halign(add_label,GTK_ALIGN_START);GtkWidget*add_row=gtk_box_new(GTK_ORIENTATION_HORIZONTAL,5);GtkWidget*add_type=gtk_combo_box_text_new();static const char*labels[]={"Clock","Date","Divider line","Headset battery","Notification sender","Notification message","App / channel","Song title","Artist","Playback progress"};for(const char*v:labels)gtk_combo_box_text_append_text(GTK_COMBO_BOX_TEXT(add_type),v);gtk_combo_box_set_active(GTK_COMBO_BOX(add_type),0);GtkWidget*add=gtk_button_new_with_label("Add");gtk_box_append(GTK_BOX(add_row),add_type);gtk_box_append(GTK_BOX(add_row),add);gtk_box_append(GTK_BOX(right),add_label);gtk_box_append(GTK_BOX(right),add_row);GtkWidget*remove=gtk_button_new_with_label("Remove");gtk_widget_set_halign(remove,GTK_ALIGN_START);gtk_box_append(GTK_BOX(right),remove);
    GtkWidget*size_row=gtk_box_new(GTK_ORIENTATION_HORIZONTAL,6);gtk_box_append(GTK_BOX(size_row),gtk_label_new("W"));GtkWidget*w=gtk_spin_button_new_with_range(1,128,1);gtk_widget_set_size_request(w,58,-1);gtk_box_append(GTK_BOX(size_row),w);gtk_box_append(GTK_BOX(size_row),gtk_label_new("H"));GtkWidget*h=gtk_spin_button_new_with_range(1,48,1);gtk_widget_set_size_request(h,58,-1);gtk_box_append(GTK_BOX(size_row),h);gtk_box_append(GTK_BOX(right),size_row);
    GtkWidget*align_row=gtk_box_new(GTK_ORIENTATION_HORIZONTAL,5);gtk_box_append(GTK_BOX(align_row),gtk_label_new("Text align"));GtkWidget*align=gtk_combo_box_text_new();for(const char*v:{"Left","Center","Right"})gtk_combo_box_text_append_text(GTK_COMBO_BOX_TEXT(align),v);gtk_combo_box_set_active(GTK_COMBO_BOX(align),0);gtk_widget_set_hexpand(align,TRUE);gtk_box_append(GTK_BOX(align_row),align);gtk_box_append(GTK_BOX(right),align_row);
    GtkWidget*align1=gtk_box_new(GTK_ORIENTATION_HORIZONTAL,5);GtkWidget*leftb=gtk_button_new_with_label("Left"),*centerxb=gtk_button_new_with_label("Center X"),*rightb=gtk_button_new_with_label("Right");for(GtkWidget*b:{leftb,centerxb,rightb}){gtk_widget_set_hexpand(b,TRUE);gtk_box_append(GTK_BOX(align1),b);}gtk_box_append(GTK_BOX(right),align1);
    GtkWidget*align2=gtk_box_new(GTK_ORIENTATION_HORIZONTAL,5);GtkWidget*topb=gtk_button_new_with_label("Top"),*centeryb=gtk_button_new_with_label("Center Y"),*bottomb=gtk_button_new_with_label("Bottom");for(GtkWidget*b:{topb,centeryb,bottomb}){gtk_widget_set_hexpand(b,TRUE);gtk_box_append(GTK_BOX(align2),b);}gtk_box_append(GTK_BOX(right),align2);
    gtk_box_append(GTK_BOX(body),left);gtk_box_append(GTK_BOX(body),right);gtk_widget_set_vexpand(body,TRUE);gtk_box_append(GTK_BOX(root),body);
    GtkWidget*footer=gtk_box_new(GTK_ORIENTATION_HORIZONTAL,8);GtkWidget*reset=gtk_button_new_with_label("Restore Windows defaults");GtkWidget*footer_hint=gtk_label_new("Resets all screens. Back discards unapplied edits.");gtk_widget_set_hexpand(footer_hint,TRUE);gtk_widget_set_halign(footer_hint,GTK_ALIGN_CENTER);GtkWidget*apply=gtk_button_new_with_label("Apply layout"),*back=gtk_button_new_with_label("Back");gtk_widget_add_css_class(apply,"suggested-action");gtk_box_append(GTK_BOX(footer),reset);gtk_box_append(GTK_BOX(footer),footer_hint);gtk_box_append(GTK_BOX(footer),apply);gtk_box_append(GTK_BOX(footer),back);gtk_box_append(GTK_BOX(root),footer);
    auto*c=new LayoutContext{this,settings,dev,scene,canvas,guides,list,add_type,w,h,align,position,d};
    gtk_drawing_area_set_draw_func(GTK_DRAWING_AREA(canvas),layout_canvas_draw,c,nullptr);
    GtkGesture*click=gtk_gesture_click_new();g_signal_connect(click,"pressed",G_CALLBACK(layout_canvas_pressed),c);gtk_widget_add_controller(canvas,GTK_EVENT_CONTROLLER(click));
    GtkGesture*drag=gtk_gesture_drag_new();g_signal_connect(drag,"drag-begin",G_CALLBACK(+[](GtkGestureDrag*,double x,double y,gpointer p){layout_canvas_pressed(nullptr,1,x,y,p);}),c);g_signal_connect(drag,"drag-update",G_CALLBACK(layout_canvas_drag),c);gtk_widget_add_controller(canvas,GTK_EVENT_CONTROLLER(drag));
    for(GtkWidget*cb:{dev,scene})g_signal_connect(cb,"changed",G_CALLBACK(layout_scope_changed),c);g_signal_connect(list,"row-selected",G_CALLBACK(layout_list_selected),c);g_signal_connect(w,"value-changed",G_CALLBACK(layout_size_changed),c);g_signal_connect(h,"value-changed",G_CALLBACK(layout_size_changed),c);g_signal_connect(align,"changed",G_CALLBACK(layout_alignment_changed),c);g_signal_connect(guides,"toggled",G_CALLBACK(+[](GtkCheckButton*,gpointer p){gtk_widget_queue_draw(static_cast<LayoutContext*>(p)->preview);}),c);
    g_signal_connect(add,"clicked",G_CALLBACK(layout_element_add),c);g_signal_connect(remove,"clicked",G_CALLBACK(layout_element_remove),c);g_signal_connect(reset,"clicked",G_CALLBACK(layout_restore_defaults),c);g_signal_connect(apply,"clicked",G_CALLBACK(layout_apply),c);g_signal_connect(back,"clicked",G_CALLBACK(layout_back),c);g_signal_connect(d,"close-request",G_CALLBACK(layout_window_close),c);
    gtk_window_set_child(GTK_WINDOW(d),root);layout_refresh(c);c->redraw_timer=g_timeout_add_seconds(1,+[](gpointer p)->gboolean{auto*c=static_cast<LayoutContext*>(p);gtk_widget_queue_draw(c->preview);return G_SOURCE_CONTINUE;},c);gtk_window_present(GTK_WINDOW(d));
}


bool App::tick(){draw_devices();return true;}

int main(int argc,char**argv){
    if(argc>1&&std::string(argv[1])=="--skip-notification"){int fd=socket(AF_UNIX,SOCK_DGRAM,0);if(fd<0)return 1;sockaddr_un addr{};addr.sun_family=AF_UNIX;std::string path=cpp_socket_path();std::snprintf(addr.sun_path,sizeof addr.sun_path,"%s",path.c_str());const char msg[]="skip-notification";int rc=sendto(fd,msg,sizeof(msg)-1,0,reinterpret_cast<sockaddr*>(&addr),sizeof addr);close(fd);return rc<0?1:0;}
    bool start_hidden=false;std::vector<char*> app_args;app_args.push_back(argv[0]);for(int i=1;i<argc;++i){if(std::string(argv[i])=="--start-hidden")start_hidden=true;else app_args.push_back(argv[i]);}
    App a;a.start_hidden=start_hidden;load_settings(a.settings);a.windows_fonts=register_windows_fonts();hid_init();a.app=gtk_application_new("com.steelseries.SteelOLED",G_APPLICATION_DEFAULT_FLAGS);g_signal_connect(a.app,"activate",G_CALLBACK(App::activate),&a);int status=g_application_run(G_APPLICATION(a.app),int(app_args.size()),app_args.data());a.blank_devices();if(a.system_bus)g_object_unref(a.system_bus);for(auto&[p,d]:a.devices)if(d.handle)hid_close(d.handle);hid_exit();g_object_unref(a.app);return status;
}
