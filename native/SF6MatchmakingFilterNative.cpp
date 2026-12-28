// SF6 Matchmaking Filter — native companion plugin (REFramework C++ plugin).
//
// Why this exists: REFramework suspends all Lua script callbacks as soon as it
// classifies the session as an "online match". The Lua GUI mod therefore only
// gets a small phase-13 window to read the opponent and call AbortMatching(2)
// (and sometimes that window is lost to a race). A native plugin is NOT
// suspended, so the actual filter logic lives here. The Lua mod stays as the
// GUI/settings front-end and writes the settings to
//   reframework/data/SF6MatchmakingFilter.native.txt
// which this DLL polls.
//
// Logic is a 1:1 port of what the two old plugins (SF6 Character Filter /
// ByeByeModernControls) do, from static analysis:
//   - read app.MatchingManager Phase / IsMatching / MatchingType
//   - Conditions from FGMatchingSetting.Condition.IsRankMatch/IsCasualMatch
//   - ignore BattleHub (BattleHubManager.IsSit)
//   - window: IsMatching && phase 13..28
//   - opponent: NetworkManager.<Session>.<FGBattle>.BattleMemberInfoList ->
//     non-self member -> BattleSetting.FighterId/InputType
//     (FighterId==0xFE -> SelectedFighterId)
//   - AbortMatching takes one argument: 2
//     phase < 18 : AbortMatching(2) -> (if the call failed) MatchEstablishCancel
//     phase >= 18: MatchEstablishCancel, then AbortMatching(2)
//   - up to 3 attempts per match, 500ms apart

#include <Windows.h>

#include <cstdarg>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <span>
#include <string>
#include <vector>

#include "API.hpp"

using namespace reframework;

namespace {

const wchar_t* kCfgName = L"SF6MatchmakingFilter.native.txt";
const wchar_t* kLogName = L"SF6MatchmakingFilter.native.log";

std::wstring g_data_dir;
std::wstring g_cfg_path;
std::wstring g_log_path;
std::wstring g_ui_rect_path;
bool g_paths_ready = false;

void init_paths() {
    if (g_paths_ready) return;
    wchar_t buf[MAX_PATH * 4]{};
    const DWORD n = GetModuleFileNameW(nullptr, buf, (DWORD)(sizeof(buf) / sizeof(buf[0])));
    std::wstring p(buf, n);
    const auto slash = p.find_last_of(L"\\/");
    std::wstring dir = (slash == std::wstring::npos) ? L"." : p.substr(0, slash);
    g_data_dir = dir + L"\\reframework\\data";
    g_cfg_path = g_data_dir + L"\\" + kCfgName;
    g_log_path = g_data_dir + L"\\" + kLogName;
    g_ui_rect_path = g_data_dir + L"\\SF6MatchmakingFilter.uirect";

    // v1.4: the config lives under %APPDATA%\SF6MatchmakingFilter, so the
    // standalone UI app (which may run with a restricted token) can write it.
    wchar_t ad[MAX_PATH * 2]{};
    if (GetEnvironmentVariableW(L"APPDATA", ad, (DWORD)(sizeof(ad) / sizeof(ad[0]))) > 0) {
        std::wstring dir2 = std::wstring(ad) + L"\\SF6MatchmakingFilter";
        CreateDirectoryW(dir2.c_str(), nullptr);
        g_cfg_path = dir2 + L"\\SF6MatchmakingFilter.native.txt";
    }
    CreateDirectoryW((dir + L"\\reframework").c_str(), nullptr);
    CreateDirectoryW(g_data_dir.c_str(), nullptr);
    g_paths_ready = true;
}

void logf(const char* fmt, ...) {
    init_paths();
    char msg[2048];
    va_list ap;
    va_start(ap, fmt);
    std::vsnprintf(msg, sizeof msg, fmt, ap);
    va_end(ap);

    SYSTEMTIME st{};
    GetLocalTime(&st);
    FILE* f = nullptr;
    _wfopen_s(&f, g_log_path.c_str(), L"ab");
    if (!f) return;
    std::fprintf(f, "[%02d:%02d:%02d.%03d] %s\n", st.wHour, st.wMinute, st.wSecond, st.wMilliseconds, msg);
    std::fclose(f);
}

// ---------------------------------------------------------------------------
// Settings (same file is rewritten by the Lua GUI whenever a setting changes)
// ---------------------------------------------------------------------------
struct Config {
    bool ranked_control[3] = {false, true, false};   // 0 classic, 1 modern, 2 dynamic
    bool casual_control[3] = {false, true, false};
    bool ranked_connection[3] = {false, false, false}; // 0 unknown, 1 wireless, 2 wired
    bool casual_connection[3] = {false, false, false};
    bool ranked_characters = true;
    bool casual_characters = true;
    bool characters[256]{};
};

Config g_cfg;
uint64_t g_cfg_last_check = 0;
FILETIME g_cfg_last_write{};
bool g_cfg_ever_loaded = false;

void default_config(Config& c) {
    c = Config{};
    for (bool& b : c.characters) b = false;
}

void parse_bools3(const char* v, bool* out3) {
    int i = 0;
    const char* p = v;
    while (*p && i < 3) {
        out3[i++] = (*p == '1');
        while (*p && *p != ',') ++p;
        if (*p == ',') ++p;
    }
}

void load_config_if_changed(uint64_t now) {
    if (now - g_cfg_last_check < 500) return;
    g_cfg_last_check = now;

    WIN32_FILE_ATTRIBUTE_DATA fad{};
    if (!GetFileAttributesExW(g_cfg_path.c_str(), GetFileExInfoStandard, &fad)) return;
    if (g_cfg_ever_loaded && CompareFileTime(&fad.ftLastWriteTime, &g_cfg_last_write) == 0) return;
    g_cfg_last_write = fad.ftLastWriteTime;
    g_cfg_ever_loaded = true;

    FILE* f = nullptr;
    _wfopen_s(&f, g_cfg_path.c_str(), L"rb");
    if (!f) return;
    std::fseek(f, 0, SEEK_END);
    const long sz = std::ftell(f);
    std::fseek(f, 0, SEEK_SET);
    std::string s;
    if (sz > 0) {
        s.resize((size_t)sz);
        const size_t rd = std::fread(&s[0], 1, (size_t)sz, f);
        s.resize(rd);
    }
    std::fclose(f);

    Config c;
    default_config(c);

    size_t pos = 0;
    while (pos < s.size()) {
        size_t eol = s.find('\n', pos);
        if (eol == std::string::npos) eol = s.size();
        std::string line = s.substr(pos, eol - pos);
        pos = eol + 1;
        if (!line.empty() && line.back() == '\r') line.pop_back();
        if (line.empty() || line[0] == '#') continue;
        const size_t eq = line.find('=');
        if (eq == std::string::npos) continue;
        const std::string key = line.substr(0, eq);
        const char* val = line.c_str() + eq + 1;

        if (key == "ranked_control") parse_bools3(val, c.ranked_control);
        else if (key == "casual_control") parse_bools3(val, c.casual_control);
        else if (key == "ranked_connection") parse_bools3(val, c.ranked_connection);
        else if (key == "casual_connection") parse_bools3(val, c.casual_connection);
        else if (key == "ranked_characters") c.ranked_characters = (val[0] == '1');
        else if (key == "casual_characters") c.casual_characters = (val[0] == '1');
        else if (key == "characters") {
            const char* p = val;
            while (*p) {
                char* end = nullptr;
                long id = std::strtol(p, &end, 10);
                if (end == p) { ++p; continue; }
                if (id > 0 && id < 256) c.characters[id] = true;
                p = end;
                while (*p == ' ' || *p == ',') ++p;
            }
        }
    }

    g_cfg = c;
    logf("config loaded: ranked=[%d%d%d] casual=[%d%d%d] rchars=%d cchars=%d",
         (int)g_cfg.ranked_control[0], (int)g_cfg.ranked_control[1], (int)g_cfg.ranked_control[2],
         (int)g_cfg.casual_control[0], (int)g_cfg.casual_control[1], (int)g_cfg.casual_control[2],
         (int)g_cfg.ranked_characters, (int)g_cfg.casual_characters);
}

// ---------------------------------------------------------------------------
// TDB cache
// ---------------------------------------------------------------------------
bool g_types_ok = false;
uint64_t g_types_last_try = 0;

API::TypeDefinition* t_mm = nullptr;
API::Field* f_mm_isMatching = nullptr;
API::Field* f_mm_matchingType = nullptr;
API::Field* f_mm_phase = nullptr;
API::Field* f_mm_fgsetting = nullptr;
API::Method* m_abort = nullptr;
API::Method* m_mec = nullptr;

API::Field* f_fgs_cond = nullptr;
API::Field* f_cond_rank = nullptr;
API::Field* f_cond_casual = nullptr;

API::Field* f_bh_issit = nullptr;

API::Field* f_nm_session = nullptr;
API::Field* f_nsm_fgbattle = nullptr;
API::Field* f_fgb_members = nullptr;
API::Field* f_fgb_selfmember = nullptr;
API::TypeDefinition* t_list = nullptr;
API::Method* m_list_count = nullptr;
API::Method* m_list_item = nullptr;

API::Field* f_member_setting = nullptr;
API::Field* f_member_memberinfo = nullptr;
API::Field* f_member_profile = nullptr;
API::Field* f_profile_shortid = nullptr;
API::Field* f_profile_iface = nullptr;

API::Field* f_setting_fighterId = nullptr;
API::Field* f_setting_selectedId = nullptr;
API::Field* f_setting_inputType = nullptr;

API::Method* m_minfo_isself = nullptr;

bool resolve_types() {
    auto& api = API::get();
    auto* tdb = api->tdb();
    if (!tdb) return false;

    t_mm = tdb->find_type("app.MatchingManager");
    if (!t_mm) return false;
    f_mm_isMatching = t_mm->find_field("<IsMatching>k__BackingField");
    f_mm_matchingType = t_mm->find_field("<MatchingType>k__BackingField");
    f_mm_phase = t_mm->find_field("Phase");
    f_mm_fgsetting = t_mm->find_field("FGMatchingSetting");
    m_abort = t_mm->find_method("AbortMatching");
    m_mec = t_mm->find_method("MatchEstablishCancel");

    auto* t_fgs = tdb->find_type("app.FGMatchingSetting");
    f_fgs_cond = t_fgs ? t_fgs->find_field("Condition") : nullptr;
    auto* t_cond = tdb->find_type("app.FGMatchingCondition");
    f_cond_rank = t_cond ? t_cond->find_field("IsRankMatch") : nullptr;
    f_cond_casual = t_cond ? t_cond->find_field("IsCasualMatch") : nullptr;

    auto* t_bh = tdb->find_type("app.BattleHubManager");
    f_bh_issit = t_bh ? t_bh->find_field("<IsSit>k__BackingField") : nullptr;

    auto* t_nm = tdb->find_type("app.network.NetworkManager");
    f_nm_session = t_nm ? t_nm->find_field("<Session>k__BackingField") : nullptr;
    auto* t_nsm = tdb->find_type("app.network.NetworkSessionManager");
    f_nsm_fgbattle = t_nsm ? t_nsm->find_field("<FGBattle>k__BackingField") : nullptr;
    auto* t_fgb = tdb->find_type("app.network.FGBattleSession");
    f_fgb_members = t_fgb ? t_fgb->find_field("BattleMemberInfoList") : nullptr;
    f_fgb_selfmember = t_fgb ? t_fgb->find_field("<SelfBattleMemberInfo>k__BackingField") : nullptr;

    t_list = f_fgb_members ? f_fgb_members->get_type() : nullptr;
    m_list_count = t_list ? t_list->find_method("get_Count") : nullptr;
    m_list_item = t_list ? t_list->find_method("get_Item") : nullptr;

    auto* t_member = tdb->find_type("app.network.FGBattleSession.FGBattleMemberInfo");
    f_member_setting = t_member ? t_member->find_field("BattleSetting") : nullptr;
    f_member_memberinfo = t_member ? t_member->find_field("MemberInfo") : nullptr;
    f_member_profile = t_member ? t_member->find_field("BattleProfile") : nullptr;

    auto* t_profile = tdb->find_type("app.network.FGBattleSession.FGBattleMemberProfileParam");
    f_profile_shortid = t_profile ? t_profile->find_field("ShortId") : nullptr;
    f_profile_iface = t_profile ? t_profile->find_field("InterfaceType") : nullptr;

    auto* t_setting = tdb->find_type("app.network.FGBattleSession.FGBattleMemberSettingParam");
    f_setting_fighterId = t_setting ? t_setting->find_field("FighterId") : nullptr;
    f_setting_selectedId = t_setting ? t_setting->find_field("SelectedFighterId") : nullptr;
    f_setting_inputType = t_setting ? t_setting->find_field("InputType") : nullptr;

    auto* t_mi = tdb->find_type("via.network.session.MemberInfo");
    m_minfo_isself = t_mi ? t_mi->find_method("get_IsSelf") : nullptr;

    const bool ok = t_mm && f_mm_isMatching && f_mm_matchingType && f_mm_phase && f_mm_fgsetting && m_abort &&
                    m_mec && f_fgs_cond && f_cond_rank && f_cond_casual && f_bh_issit && f_nm_session &&
                    f_nsm_fgbattle && f_fgb_members && t_list && m_list_count && m_list_item && f_member_setting &&
                    f_member_memberinfo && f_setting_fighterId && f_setting_selectedId && f_setting_inputType &&
                    m_minfo_isself;
    return ok;
}

// ---------------------------------------------------------------------------
// Field / method helpers
// ---------------------------------------------------------------------------
template <typename T>
bool readf(API::ManagedObject* o, API::Field* f, T& out) {
    if (!o || !f) return false;
    void* p = f->get_data_raw((void*)o, false);
    if (!p) return false;
    std::memcpy(&out, p, sizeof(T));
    return true;
}

API::ManagedObject* reado(API::ManagedObject* o, API::Field* f) {
    API::ManagedObject* r = nullptr;
    readf(o, f, r);
    return r;
}

int list_count(API::ManagedObject* list) {
    std::span<void*> a;
    auto r = m_list_count->invoke(list, a);
    if (r.exception_thrown) return -1;
    return (int)r.dword;
}

API::ManagedObject* list_item(API::ManagedObject* list, int i) {
    void* arg = (void*)(uintptr_t)i;
    std::span<void*> a(&arg, 1);
    auto r = m_list_item->invoke(list, a);
    if (r.exception_thrown) return nullptr;
    return (API::ManagedObject*)r.ptr;
}

bool minfo_isself(API::ManagedObject* mi) {
    std::span<void*> a;
    auto r = m_minfo_isself->invoke(mi, a);
    if (r.exception_thrown) return false;
    return r.byte != 0;
}

bool call_abort(API::ManagedObject* mm) {
    void* arg = (void*)(uintptr_t)2;
    std::span<void*> a(&arg, 1);
    auto r = m_abort->invoke(mm, a);
    if (r.exception_thrown) logf("AbortMatching(2) threw");
    return !r.exception_thrown;
}

bool call_mec(API::ManagedObject* mm) {
    std::span<void*> a;
    auto r = m_mec->invoke(mm, a);
    if (r.exception_thrown) logf("MatchEstablishCancel threw");
    return !r.exception_thrown;
}

void do_cancel(API::ManagedObject* mm, int phase) {
    if (phase < 18) {
        if (call_abort(mm)) return;
    }
    call_mec(mm);
    if (phase >= 18) call_abort(mm);
}

struct Opponent {
    bool known = false;
    int fighterId = 0;
    int input = -1;
    int conn = -1;   // via.network.core.InterfaceType: 0 unknown, 1 wireless, 2 wired
};

API::ManagedObject* read_fgb() {
    auto& api = API::get();
    auto* nm = api->get_managed_singleton("app.network.NetworkManager");
    if (!nm) return nullptr;
    auto* session = reado(nm, f_nm_session);
    if (!session) return nullptr;
    return reado(session, f_nsm_fgbattle);
}

// Diagnostic: dump every member of the battle member list (self detection)
void dump_members(const char* tag) {
    auto* fgb = read_fgb();
    if (!fgb) {
        logf("members[%s]: no fgb session", tag);
        return;
    }
    auto* list = reado(fgb, f_fgb_members);
    if (!list) {
        logf("members[%s]: no list", tag);
        return;
    }
    auto* selfp = f_fgb_selfmember ? reado(fgb, f_fgb_selfmember) : nullptr;
    const int count = list_count(list);
    logf("members[%s]: count=%d selfmember=%p", tag, count, (void*)selfp);
    if (count <= 0 || count > 8) return;
    for (int i = 0; i < count; ++i) {
        auto* member = list_item(list, i);
        if (!member) {
            logf("  [%d] null", i);
            continue;
        }
        auto* mi = reado(member, f_member_memberinfo);
        int isself = -1, threw = 0;
        if (mi) {
            std::span<void*> a;
            auto r = m_minfo_isself->invoke(mi, a);
            threw = (int)r.exception_thrown;
            isself = r.exception_thrown ? -1 : (r.byte != 0 ? 1 : 0);
        }
        auto* setting = reado(member, f_member_setting);
        int fid = -1, sel = -1, inp = -1;
        if (setting) {
            int8_t inp8 = -1;
            readf(setting, f_setting_fighterId, fid);
            readf(setting, f_setting_selectedId, sel);
            readf(setting, f_setting_inputType, inp8);
            inp = (int)inp8;
        }
        uint32_t shortid = 0;
        if (auto* prof = reado(member, f_member_profile)) {
            if (f_profile_shortid) readf(prof, f_profile_shortid, shortid);
        }
        logf("  [%d] member=%p mi=%p isself=%d(threw=%d) ptrself=%d fid=%d sel=%d inp=%d shortid=%u", i, (void*)member,
             (void*)mi, isself, threw, (int)(selfp && member == selfp), fid, sel, inp, shortid);
    }
}

Opponent read_opponent() {
    Opponent out{};
    auto* fgb = read_fgb();
    if (!fgb) return out;
    auto* list = reado(fgb, f_fgb_members);
    if (!list) return out;
    auto* selfp = f_fgb_selfmember ? reado(fgb, f_fgb_selfmember) : nullptr;

    const int count = list_count(list);
    if (count <= 0 || count > 8) return out;

    for (int i = 0; i < count; ++i) {
        auto* member = list_item(list, i);
        if (!member) continue;
        if (selfp && member == selfp) continue;
        auto* mi = reado(member, f_member_memberinfo);
        if (mi && minfo_isself(mi)) continue;
        auto* setting = reado(member, f_member_setting);
        if (!setting) continue;

        int fid = 0, sel = 0;
        int8_t inp = -1;
        readf(setting, f_setting_fighterId, fid);
        readf(setting, f_setting_selectedId, sel);
        readf(setting, f_setting_inputType, inp);
        if (fid == 0xFE) fid = sel;
        if (fid > 0) {
            out.known = true;
            out.fighterId = fid;
            out.input = (inp >= 0 && inp <= 2) ? (int)inp : -1;
            if (auto* prof = reado(member, f_member_profile)) {
                if (f_profile_iface) {
                    int iface = -1;
                    if (readf(prof, f_profile_iface, iface) && iface >= 0 && iface <= 2) out.conn = iface;
                }
            }
            return out;
        }
    }
    return out;
}

// ---------------------------------------------------------------------------
// Main logic (runs on the game thread via on_pre_application_entry BeginRendering)
// ---------------------------------------------------------------------------
int g_attempts = 0;
uint64_t g_last_attempt = 0;

bool g_in_window = false;
int g_logged_phase = -1;
bool g_logged_matching = false;
uint64_t g_last_hb = 0;
bool g_logged_opp = false;
int g_dump_phase = -1;  // last phase we dumped the member list for
constexpr int kActMinPhase = 16;  // DIAG: wait for opponent data before deciding

void tick() {
    init_paths();

    if (!g_types_ok) {
        const uint64_t now = GetTickCount64();
        if (now - g_types_last_try < 1000) return;
        g_types_last_try = now;
        if (!resolve_types()) {
            logf("TDB resolve failed");
            return;
        }
        g_types_ok = true;
        logf("TDB resolved OK");
        return;
    }

    load_config_if_changed(GetTickCount64());

    auto& api = API::get();
    auto* mm = api->get_managed_singleton("app.MatchingManager");
    if (!mm) return;

    bool is_matching = false;
    int mtype = 0;
    int phase = 0;
    readf(mm, f_mm_isMatching, is_matching);
    readf(mm, f_mm_matchingType, mtype);
    readf(mm, f_mm_phase, phase);

    bool is_sit = false;
    if (auto* bh = api->get_managed_singleton("app.BattleHubManager")) {
        readf(bh, f_bh_issit, is_sit);
    }

    bool cond_rank = false, cond_casual = false;
    if (auto* fgs = reado(mm, f_mm_fgsetting)) {
        if (auto* cond = reado(fgs, f_fgs_cond)) {
            readf(cond, f_cond_rank, cond_rank);
            readf(cond, f_cond_casual, cond_casual);
        }
    }

    const bool valid_type = (mtype == 1 || mtype == 2 || mtype == 6);
    bool ranked = false, casual = false;
    if (cond_rank || cond_casual) {
        ranked = cond_rank;
        casual = cond_casual;
    } else if (mtype == 1) {
        ranked = true;
    } else if (mtype == 2) {
        casual = true;
    } else if (mtype == 6) {
        ranked = casual = true;
    }

    const bool in_window = is_matching && !is_sit && phase >= 13 && phase <= 28 && valid_type && (ranked || casual);

    Opponent opp{};
    if (is_matching && !is_sit && phase >= 9 && phase <= 28 && valid_type) {
        if (phase != g_dump_phase) {
            g_dump_phase = phase;
            char tag[32];
            std::snprintf(tag, sizeof tag, "p%d", phase);
            dump_members(tag);
        }
        opp = read_opponent();
        if (opp.known && !g_logged_opp) {
            logf("opponent data arrived at phase=%d: fighter=%d input=%d conn=%d", phase, opp.fighterId, opp.input, opp.conn);
        }
        if (!opp.known) g_logged_opp = false;
        else g_logged_opp = true;
    } else {
        g_logged_opp = false;
        g_dump_phase = -1;
    }

    const bool act_window = in_window && phase >= kActMinPhase;
    bool skip = false;
    const char* reason = "";
    if (act_window && opp.known) {
        const int idx = opp.input;  // 0..2 valid, -1 unknown
        if (ranked) {
            if (idx >= 0 && g_cfg.ranked_control[idx]) { skip = true; reason = "ranked-control"; }
            if (g_cfg.ranked_characters && g_cfg.characters[opp.fighterId]) { skip = true; reason = "ranked-char"; }
            if (opp.conn >= 0 && opp.conn < 3 && g_cfg.ranked_connection[opp.conn]) { skip = true; reason = "ranked-conn"; }
        }
        if (casual) {
            if (idx >= 0 && g_cfg.casual_control[idx]) { skip = true; reason = "casual-control"; }
            if (g_cfg.casual_characters && g_cfg.characters[opp.fighterId]) { skip = true; reason = "casual-char"; }
            if (opp.conn >= 0 && opp.conn < 3 && g_cfg.casual_connection[opp.conn]) { skip = true; reason = "casual-conn"; }
        }
    }

    if (!act_window || !skip) {
        g_attempts = 0;
        g_last_attempt = 0;
    } else if (g_attempts < 3) {
        const uint64_t now = GetTickCount64();
        if (g_attempts == 0 || now - g_last_attempt >= 500) {
            ++g_attempts;
            g_last_attempt = now;
            do_cancel(mm, phase);
            logf("[SKIP] attempt=%d/3 mode=%d phase=%d fighter=%d input=%d reason=%s conn=%d", g_attempts, mtype, phase,
                 opp.fighterId, opp.input, reason, opp.conn);
        }
    }

    if (is_matching != g_logged_matching || (is_matching && phase != g_logged_phase)) {
        logf("state: matching=%d type=%d phase=%d sit=%d window=%d opp=%d/%d", (int)is_matching, mtype, phase,
             (int)is_sit, (int)in_window, (int)opp.known, opp.input);
        g_logged_matching = is_matching;
        g_logged_phase = is_matching ? phase : -1;
    }

    g_in_window = in_window;

    if (is_matching) {
        const uint64_t now_s = GetTickCount64() / 1000;
        if (now_s != g_last_hb) {
            g_last_hb = now_s;
            logf("hb: phase=%d window=%d opp=%d/%d/%d skip=%d conn=%d", phase, (int)in_window, (int)opp.known,
                 opp.fighterId, opp.input, (int)skip, opp.conn);
        }
    }
}

}  // namespace


// Called by REFramework for every window message. Returning false swallows the
// message (does NOT reach the game). We only swallow mouse messages when the
// pointer is inside our Lua window's rectangle (written each frame to .uirect).
static bool on_ref_message(HWND hwnd, UINT msg, WPARAM wparam, LPARAM lparam) {
    switch (msg) {
    case WM_MOUSEMOVE:
    case WM_LBUTTONDOWN: case WM_LBUTTONUP: case WM_LBUTTONDBLCLK:
    case WM_RBUTTONDOWN: case WM_RBUTTONUP: case WM_RBUTTONDBLCLK:
    case WM_MBUTTONDOWN: case WM_MBUTTONUP: case WM_MBUTTONDBLCLK:
    case WM_XBUTTONDOWN: case WM_XBUTTONUP:
        break;
    default:
        return true;
    }

    init_paths();
    FILE* f = nullptr;
    _wfopen_s(&f, g_ui_rect_path.c_str(), L"rt");
    if (!f) return true;
    int vis = 0, x = 0, y = 0, w = 0, h = 0;
    const int n = std::fscanf(f, "%d %d %d %d %d", &vis, &x, &y, &w, &h);
    std::fclose(f);
    if (n != 5 || vis != 1 || w <= 0 || h <= 0) return true;

    const int mx = (int)(short)LOWORD(lparam);
    const int my = (int)(short)HIWORD(lparam);
    if (mx >= x && mx < x + w && my >= y && my < y + h) {
        static int g_block_logs = 0;
        if (msg == WM_LBUTTONDOWN && g_block_logs < 20) {
            ++g_block_logs;
            logf("on_message blocked LBUTTONDOWN at %d,%d (rect %d,%d %d,%d)", mx, my, x, y, w, h);
        }
        return false;  // inside our window: block the click from reaching the game
    }
    return true;
}

extern "C" __declspec(dllexport) void reframework_plugin_required_version(REFrameworkPluginVersion* version) {
    version->major = REFRAMEWORK_PLUGIN_VERSION_MAJOR;
    version->minor = REFRAMEWORK_PLUGIN_VERSION_MINOR;
    version->patch = REFRAMEWORK_PLUGIN_VERSION_PATCH;
}

extern "C" __declspec(dllexport) bool reframework_plugin_initialize(const REFrameworkPluginInitializeParam* param) {
    init_paths();
    logf("=== SF6 Matchmaking Filter NATIVE 1.0.5 (conn) loading ===");
    try {
        API::initialize(param);
    } catch (...) {
        logf("API::initialize threw");
        return false;
    }
    auto* f = param->functions;
    if (f && f->on_pre_application_entry) {
        f->on_pre_application_entry("BeginRendering", tick);
    }
    if (f && f->on_message) {
        f->on_message((REFOnMessageCb)on_ref_message);
        logf("ui message filter registered");
    }
    logf("native plugin initialized");
    return true;
}

BOOL APIENTRY DllMain(HANDLE, DWORD reason, LPVOID) { return TRUE; }
