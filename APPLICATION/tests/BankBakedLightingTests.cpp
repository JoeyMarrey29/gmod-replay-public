#include "demo/LightSwitches.h"
#include "demo/BankShutters.h"
#include "source/bsp/BspReader.h"
#include <chrono>
#include <cmath>
#include <iostream>
#include <stdexcept>
void require(bool value,const char* text) { if(!value) throw std::runtime_error(text); }
int wmain(int argc,wchar_t** argv) try {
    using namespace gmod::demo;
    using namespace gmod::source::bsp;
    DemoData demo;
    demo.light_switches={{0,35,1},{0,36,1},{0,37,0},{0,38,0},{2,35,0},{2,37,1},{8,35,1},{8,37,0}};
    // On the bank's map styles 35 and 36 are its everyday lights, 37 and 38 its raid lights.
    const auto lit=[](const std::array<float,32>& switches,int style) { return switches[static_cast<std::size_t>(style-32)]; };
    DemoProp shutter;shutter.animations={{0,3,0,1},{2,2,0,1},{8,0,0,0}};
    require(bank_shutter_animation_at(shutter,3)->sequence==2,"Recorded shutter closing sequence lost");
    require(bank_shutter_cycle(*bank_shutter_animation_at(shutter,3),20,1,false)==1,"Closed shutter restarted");
    require(bank_shutter_animation_at(shutter,1)->sequence==3,"Shutter rewind failed");
    DemoProp reentry;
    record_bank_shutter_animation(reentry,{2,2,0,1},false);
    record_bank_shutter_animation(reentry,{8,2,0,1},false);
    require(reentry.animations.size()==1 && bank_shutter_cycle(reentry.animations.back(),8,2,false)==1,
        "PVS reentry restarted a shutter that had already closed");
    record_bank_shutter_animation(reentry,{9,2,0,1},true);
    require(reentry.animations.size()==2,"Explicit cycle reset could not restart shutter animation");
    PropKey authored;authored.has_position=true;authored.x=-9038;authored.y=3775;authored.z=1501;
    reentry.keys={authored};
    const float map_origin[]{-9038,3775,1501},wrong_origin[]{-9040,3775,1501};
    require(bank_shutter_matches_origin(reentry,map_origin),"Shutter could not match a map with shifted entity IDs");
    require(!bank_shutter_matches_origin(reentry,wrong_origin),"Shutter matched the wrong authored position");
    require(lit(light_switches_at(demo,1),35)==1 && lit(light_switches_at(demo,1),37)==0,"Initial bank lighting missing");
    require(lit(light_switches_at(demo,2),37)==1,"Raid lighting switch missing");
    require(lit(light_switches_at(demo,8),35)==1,"Normal lighting did not return");
    require(lit(light_switches_at(demo,3),35)==0,"Backward raid seek failed");
    require(lit(light_switches_at(demo,0),35)==1 && lit(light_switches_at(demo,0),33)<0,"Rewind to normal failed");
    if(argc>=2) {
        BspReader bsp(argv[1]);bsp.read();
        const auto& atlas=bsp.lightmap_atlas();
        require(atlas.styled!=nullptr,"Map has no switchable lightmaps");
        require(atlas.styled->initial[35]==1 && atlas.styled->initial[37]==0,"Startup bank light state incorrect");
        auto alert=atlas.styled->initial;alert[35]=alert[36]=0;alert[37]=alert[38]=1;
        const auto changed=lightmap_patches(*atlas.styled,atlas.styled->initial,alert);
        require(!changed.empty(),"Raid switch changed no baked surfaces");
        const auto restored=lightmap_patches(*atlas.styled,alert,atlas.styled->initial);
        for(const auto& patch:restored) for(int y=0;y<patch.height;++y) for(int x=0;x<patch.width;++x)
            require(patch.texels[y*patch.width+x]==atlas.texels[(patch.y+y)*atlas.width+patch.x+x],"Normal lightmap restoration differs");
        const auto probe_start=std::chrono::steady_clock::now();
        const auto probe=bsp.make_probe();
        const auto probe_ms=std::chrono::duration<double,std::milli>(std::chrono::steady_clock::now()-probe_start).count();
        const auto normal=probe.light_styles();
        auto raid=normal;raid[35]=raid[36]=0;raid[37]=raid[38]=1;
        const auto sampled=[&](const Vec3& p,const LightStyleWeights& styles) { probe.set_light_styles(styles);return probe.sample(p); };
        float delta=0;
        for(const Vec3 p:{Vec3{-9450,3650,1400},Vec3{-9800,3600,1400},Vec3{-10300,3500,1080}}) {
            const auto n=sampled(p,normal),r=sampled(p,raid);
            for(int face=0;face<6;++face) for(int c=0;c<3;++c) delta+=std::fabs(n.color[face][c]-r.color[face][c]);
        }
        require(delta>0.05f,"Model lighting did not change for raid state");
        const auto outside=sampled({-5000,-900,1000},normal);
        const auto outside_raid=sampled({-5000,-900,1000},raid);
        for(int face=0;face<6;++face) for(int c=0;c<3;++c)
            require(outside.color[face][c]==outside_raid.color[face][c],"Bank lighting affected unrelated area");
        probe.set_light_styles(normal);
        float checksum=0;
        const auto start=std::chrono::steady_clock::now();
        for(int i=0;i<20000;++i) {
            const Vec3 p{-10000.0f+(i%10)*110.0f+float((i/100)%32),3300.0f+((i/10)%10)*30.0f,1400};
            checksum+=probe.sample(p).color[0][0];
        }
        const auto query_ms=std::chrono::duration<double,std::milli>(std::chrono::steady_clock::now()-start).count();
        std::cout << "LIGHT_SWITCHES patches=" << changed.size() << " probe_ms=" << probe_ms << " model_light_delta=" << delta << '\n';
        std::cout << "PROBE_BENCHMARK queries=20000 ms=" << query_ms << " checksum=" << checksum << '\n';
        if(argc==4) {
            const std::atomic<bool> cancel{false};
            const auto captured=load_demo(argv[2],argv[3],[](float,const std::string&){},cancel);
            require(!captured.light_switches.empty(),"Captured demo lightstyles missing");
            int shutters=0;
            for(const auto& prop:captured.props) if(!prop.animations.empty()) {
                require(prop.model>=0 && is_bank_shutter(captured.models[prop.model]),"Unrelated map model acquired animation overhead");
                require(prop.map_attached,"Bank shutter was not attached to its authored map model");
                require(prop.animations.front().time>20 && prop.animations.front().time<30,"Shutter timestamps were not rescaled");
                ++shutters;
            }
            require(shutters==2,"Missing captured bank shutter models");
            require(lit(light_switches_at(captured,0),35)==1 && lit(light_switches_at(captured,0),37)==0,
                "Captured bank lightstyles decoded incorrectly");
            std::cout << "PASS captured bank style changes=" << captured.light_switches.size() << '\n';
        }
    }
    std::cout << "PASS baked bank state changes and rewind\n";
    return 0;
} catch(const std::exception& error) { std::cerr << "FAIL: " << error.what() << '\n';return 1; }
