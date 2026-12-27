using System.Collections.Frozen;

namespace FastFileLib;

/// <summary>Script API names from the BLUS30192 SP and MP binding tables documented in
/// WaW Online Research, ghidra/reports/sp/script-*.md. These establish names, not signatures.
/// Use the union of SP and MP because a zone alone does not establish the active mode.</summary>
internal static class WaWScriptBindings
{
    public static FrozenSet<string> NamesFor(bool client, bool method) =>
        method ? Methods : client ? Clients : Globals;

    public static bool Contains(string name, bool client, bool method) => NamesFor(client, method).Contains(name);

    private static FrozenSet<string> Names(string text) =>
        text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> Globals = Names("""
        abs absangleclamp180 acos activateclientexploder addcylinderinfluencer addnodetocurve addspawnpoints
        addsphereinfluencer addtestclient allclientsprint ambientplay ambientstop amplify amplifystop angleclamp180
        anglestoforward anglestoright anglestoup animhasnotetrack announcement artilleryiconlocation asin assert
        assertex assertmsg atan badplace_arc badplace_brush badplace_cylinder badplace_delete badplacesenable ban
        battlemap_addmarker battlemap_removemarker bbprint bloodimpact boundswouldtelefrag breakrope buildcurve
        bulletspread bullettrace bullettracepassed bullettracer canspawnturret ceil changelevel cinematic
        cinematicingame cinematicingameloop cinematicingameloopfromfastfile cinematicingameloopresident
        cinematicingamesync clear_objective_squad clearallcorpses clearlocalizedstrings clearspawnpoints
        clearspawnpointsbaseweight clientannouncement clientprint clientsysregister clientsyssetstate closefile
        closer collisiontestpointsinbox collisiontestpointsincone collisiontestpointsincylinder
        collisiontestpointsinpill collisiontestpointsinsphere combineangles commitsave coopinfo cos
        createdynentandlaunch createprintchannel createrope createsquad cruncharray deactivateclientexploder
        deleterope disabledestructiblepieces disablegrenadesuicide distance distance2d distancesquared
        drawcompassfriendlies drawcurve earthquake enablealldestructiblepieces enablegrenadesuicide enableinfluencer
        endlobby endparty exitlevel fgetarg findanimbyname findpath floor forcelevelend fprintfields fprintln
        freadln freecurve getaiarray getaispeciesarray getaitriggerflags getallnodes getallvehiclenodes
        getangledelta getanimframecount getanimlength getarraykeys getassignedteam getatrloaded getbrushmodelcenter
        getcommandfromkey getcurve getcurvecurpos getcurveserverpos getcycleoriginoffset getdate getdebugdvar
        getdebugdvarfloat getdebugdvarint getdifficulty getdvar getdvarfloat getdvarint getent getentarray
        getentbynum getfxvisibility getkeybinding getmapsundirection getmapsunlight getmaxvehicles getmovedelta
        getnode getnodearray getnorthyaw getnotetracktimes getnumconnectedplayers getnumexpectedplayers getnumparts
        getnumrestarts getnumvehicles getpartname getpersistentprofilevar getplayers getplayersquad getplayersquadid
        getreflectionlocs getreflectionorigin getrope getsnapshotindexarray getsortedspawnpoints getspawnerarray
        getspawnerteamarray getstartangles getstartorigin getstarttime getsubstr getteamplayersalive getteamradar
        getteamscore gettime gettimescale getvehiclenode getvehiclenodearray getweaponclipmodel getweaponmodel
        grenadeexplosioneffect hascollectible int iprintln iprintlnbold isai isalive isarray iscoopepd isdefined
        isgodmode isnodeoccupied isplayer isplayernumber issaverecentlyloaded issavesuccessful issentient
        isspawnpointvisible issplitscreen issquadleader isstring issubstr isturretactive isturretfiring
        isvalidgametype isweaponcliponly isweapondetonationtimed kick leavesquad length lengthsquared
        lerpsundirection line linelist loadfx locksquad logprint logstring magicbullet makedvarserverinfo map
        map_restart mapexists matchend matrix4x4transformpoints max min missile_createattractorent
        missile_createattractororigin missile_createrepulsorent missile_createrepulsororigin missile_deleteattractor
        missionfailed missionsuccess modelhasphyspreset musicplay musicstop newclienthudelem newdebughudelem
        newhudelem newscorehudelem newsquadhudelem newteamhudelem numremoteclients obituary obituary_squad
        objective_add objective_additionalcurrent objective_additionalposition objective_current objective_delete
        objective_icon objective_onentity objective_position objective_ring objective_squad objective_state
        objective_string objective_string_nomessage objective_team oktospawn openfile physicsexplosioncylinder
        physicsexplosionsphere physicsjolt physicstrace player_setoffscreendownmaterial player_setoffscreenmaterial
        playerphysicstrace playerpositionvalid playfx playfxontag playloopedfx playrumblelooponposition
        playrumbleonposition playsoundatposition pointonsegmentnearesttopoint positionwouldtelefrag precacheheadicon
        precacheitem precachelocationselector precachemenu precachemodel precacherumble precacheshader
        precacheshellshock precachestatusicon precachestring precacheturret precachevehicle print print3d println
        qsortscoredspawnpointsascending quitlobby quitparty radiusdamage randomfloat randomfloatrange randomint
        randomintrange recordplayerstats refreshhudammocounter refreshhudcompass removeinfluencer
        reportclientdisconnected reportmtu resetailimit resetcurve resetsundirection resetsunlight resettimeout
        reviveobituary savegame savegamenocommit searchforonlinegames sendranks setailimit setarchive
        setclientnamemode setcollectible setculldist setcurvebspline setcurvecameraent setcurvenotifyent
        setcurverounded setcurvesmooth setcurvespeed setdebugangles setdebugorigin setdebugsideswitch setdvar
        setexpfog setgameendtime setinfluencerteammask setmapcenter setminimap setmissiondvar setnodepriority
        setnorthyaw setpersistentprofilevar setphysicsgravitydir setplayerignoreradiusdamage setplayerteamrank
        setprintchannel setsaveddvar setspawnpointrandomvariation setspawnpointsbaseweight setsundirection
        setsunlight setteamradar setteamscore settimescale setturretnode setuinextlevel setvolfog setvotenocount
        setvotestring setvotetime setvoteyescount setwinningplayer setwinningteam sighttracepassed sin
        snapshotacknowledged soundexists soundfade spawn spawncollision spawnfx spawnhelicopter spawnplane
        spawnstruct spawnturret spawnvehicle splitviewallowed sqrt startcurve startparty startprivatematch
        stopallrumbles stopcinematicingame stopcurve strtok tablelookup tablelookupistring tan
        target_clearreticlelockon target_getarray target_isincircle target_isinrect target_istarget target_remove
        target_set target_setattackmode target_setjavelinonly target_setoffscreenshader target_setshader
        target_startreticlelockon timedradiusdamage tolower triggerfx unlocksquad unsetcollectible unsetturretnode
        updateclientnames updategamerprofile vectorcross vectordot vectorfromlinetopoint vectorlerp vectornormalize
        vectortoangles visionsetberserker visionsetlaststand visionsetnaked visionsetnight visionsetvampire
        waterplop watersimenable weaponaltweaponname weaponbayonetinfo weaponclass weaponclipsize weaponcliptype
        weaponfightdist weaponfiretime weaponhasbayonet weaponinventorytype weaponisboltaction weaponisgasweapon
        weaponissemiauto weaponissniperweapon weaponmaxammo weaponmaxdist weaponmountable weaponstartammo weapontype
        worldentnumber
        """);

    private static readonly FrozenSet<string> Methods = Names("""
        addaieventlistener addvehicletocompass adsbuttonpressed aimatpos allowads allowcrouch allowedstances
        allowjump allowlean allowmelee allowprone allowspectateteam allowsprint allowstand animcustom animmode
        animrelative animscripted anyammoforweaponmodes attach attachpath attackbuttonpressed beginlocationselection
        beginprediction bloodimpact buttonpressed cameralinktocurve canattackenemynode cansee canshoot canuseturret
        changefontscaleovertime checkcoverexitposwithpath checkgrenadelaunch checkgrenadelaunchpos checkgrenadethrow
        checkgrenadethrowpos checkprone clearalltextafterhudelem clearanim clearenemy clearentityowner
        clearentitytarget clearfixednodesafevolume cleargoalvolume cleargoalyaw cleargunnertarget clearlookatent
        clearperks clearpitchorient clearpotentialthreat cleartargetent cleartargetentity cleartargetyaw
        clearturrettarget clientclaimtrigger clientreleasetrigger clientsyssetstate cloneplayer closeingamemenu
        closemenu connectpaths damageconetrace deactivatechannelvolumes deactivatereverb delete depthinwater
        depthofplayerinwater destroy detach detachall detonate devaddpitch devaddroll devaddyaw disableaimassist
        disableberserker disablegrenadetouchdamage disablegunnerfiring disableinvulnerability disableoffhandweapons
        disableturretdismount disableweaponcycling disableweapons disconnectpaths dodamage dontinterpolate dospawn
        dropitem dropweapon dumpanims dumphistory enableaimassist enableberserker enablegrenadetouchdamage
        enablehealthshield enableinvulnerability enablelinkto enableoffhandweapons enableturretdismount
        enableweaponcycling enableweapons endlocationselection endprediction enterprone eqoff eqon exitprone
        fadeovertime findbestcovernode findcovernode findreacquiredirectpath findreacquirenode
        findreacquireproximatepath finishactordamage finishplayerdamage finishvehicledamage
        finishvehicleradiusdamage firegrenadelauncher firegunnerweapon fireweapon flagenemyunattackable
        forceteleport forceviewmodelanimation fragbuttonpressed freehelicopter freevehicle freezecontrols getabsmaxs
        getabsmins getaivelocity getammocount getangles getanglestolikelyenemypath getanimassettype
        getanimcurrframecount getanimtime getattachignorecollision getattachmodelname getattachpos getattachsize
        getattachtagname getcentroid getclanid getclanname getcorpseanim getcovernode getcurrentarcadehighscore
        getcurrentoffhand getcurrentweapon getcurrentweaponclipammo getdebugeye getenginevolume getentitynumber
        getentnum geteye geteyeapprox getfixednodesafevolume getflashbangedstrength getfractionmaxammo
        getfractionstartammo getgoalspeedmph getgoalvolume getgroundenttype getguid gethitenttype gethityaw
        getlightcolor getlightexponent getlightfovinner getlightfovouter getlightintensity getlightradius getmaxs
        getmins getmotionangle getnegotiationendnode getnegotiationstartnode getnormalhealth getnormalizedmovement
        getoccupantseat getoffhandsecondaryclass getorigin getplayerangles getplayerconnectionstate
        getplayerviewheight getreacquirenode getscoremultiplier getseatfiringangles getseatfiringorigin
        getseatoccupant getshootatpos getspeed getspeedmph getstance getstat gettagangles gettagorigin getteam
        gettreadhealth getturret getturretowner getturrettarget getvehicleoccupied getvehicleowner getvehoccupants
        getvelocity getviewmodel getvisionsetnaked getweaponammoclip getweaponammostock getweaponslist
        getweaponslistprimaries getwheelsurface getxuid ghost giveachievement givemaxammo givestartammo giveweapon
        hasagrenadepulledback haseq haseyes hasperk hasusedweapon hasweapon hide hidepart hideviewmodel iprintln
        iprintlnbold isbeingwatched isdeflected isfiring isfiringturret isflared isgunnerfiring isingoal
        isinsecondchance isinvehicle isknownenemyinradius isknownenemyinvolume islookingat ismantling
        ismartyrdomgrenade ismeleeing ismovesuppressed isonground isonladder ispathdirect ispoisoned isragdoll
        isstanceallowed issuppressed issuppressionwaiting isswitchingweapons istalking isthrowinggrenade istouching
        isturretready isvehicleimmunetodamage isvehicleusable iswaitingonsound itemweaponsetammo joltbody knockback
        laseroff laseron launch launchbomb launchragdoll launchvehicle lerpposition linkto localtoworldcoords
        locklightvis logstring lookatentity magicgrenade magicgrenademanual magicgrenadetype makefakeai
        makegrenadedud maketurretunusable maketurretusable makevehicleunusable makevehicleusable
        maymovefrompointtopoint maymovetopoint melee meleebuttonpressed missile_settarget movegravity moveovertime
        moveto movex movey movez nearnode needsrevive netupdate nightvisionforceoff notifyoncommand notsolid
        openmenu openmenunomouse orientmode physicslaunch pickupgrenade pingplayer placespawnpoint
        playbattlechattertoteam playerads playeranimscriptevent playeranimscripteventend playerlinkto
        playerlinktoabsolute playerlinktocamera playerlinktodelta playersetgroundreferenceent playersighttrace
        playlocalsound playloopsound playrumblelooponentity playrumbleonentity playsound playsoundasmaster
        playsoundtoplayer playsoundtoteam precachespawner predictanim predictoriginandangles pushplayer radiusdamage
        reacquiremove reacquirestep releaseclaimedtrigger removeaieventlistener removeplayerfromstatslb
        removevehiclefromcompass reset resetmissiledetonationtime resetspreadoverride restoredefaultdroppitch
        resumespeed returnplayercontrol revive reviveplayer rotatepitch rotateroll rotateto rotatevelocity rotateyaw
        sayall sayteam scaleovertime seathasweapon secondaryoffhandbuttonpressed sendleaderboards setacceleration
        setactionslot setaimanims setaimanimweights setairresistance setaispread setanim setanimknob setanimknoball
        setanimknoballlimited setanimknoballlimitedrestart setanimknoballrestart setanimknoblimited
        setanimknoblimitedrestart setanimknobrestart setanimlimited setanimlimitedrestart setanimrestart
        setanimstate setanimtime setautopickup setblur setbottomarc setburn setcandamage setchannelvolumes
        setclientdvar setclientdvars setclock setclockup setcontents setconvergencetime setcursorhint setdamagestage
        setdeceleration setdefaultdroppitch setdepthoffield setdoublevision setelectrified setenemymodel
        setengagementmaxdist setengagementmindist setenginevolume setentertime setentityowner setentitytarget
        setexpfog setexploderid setfixednodesafevolume setflaggedanim setflaggedanimknob setflaggedanimknoball
        setflaggedanimknoballrestart setflaggedanimknoblimited setflaggedanimknoblimitedrestart
        setflaggedanimknobrestart setflaggedanimlimited setflaggedanimlimitedrestart setflaggedanimrestart
        setflashbanged setflashbangimmunity setfriendlychain setgametypestring setgoalentity setgoalnode setgoalpos
        setgoalvolume setgoalyaw setgunnertargetent setgunnertargetvec sethealthpercent sethintstring sethoverparams
        sethudwarningtype setinvisibletoplayer setleftarc setlightcolor setlightexponent setlightfovrange
        setlightintensity setlightradius setlookat setlookatanimnodes setlookatcurve setlookatdirection setlookatent
        setlookatentity setlookatorigin setlookattext setlookatyawlimits setmapnamestring setmaxpitchroll setmode
        setmodel setmovespeedscale setneargoalnotifydist setnormalhealth setoffhandsecondaryclass setorigin setperk
        setplanebarrelroll setplanegoalpos setplayerangles setplayernamestring setplayerspread setpotentialthreat
        setproneanimnodes setpulsefx setrank setreverb setrevivehintstring setrightarc setruntopos
        setscoremultiplier setshader setshadowhint setsoundblend setspawnerteam setspawnweapon setspeed
        setspeedimmediate setspreadoverride setstablemissile setstance setstat setstatbit setstatlbbyname
        setsuppressiontime setswitchnode settalktospecies settargetent settargetentity settargetyaw
        setteamfortrigger settenthstimer settenthstimerup settext settimer settimerup settoparc settransported
        setturningability setturretaccuracy setturretanim setturretignoregoals setturrettargetent setturrettargetvec
        setturretteam setvalue setvehgoalpos setvehiclelookattext setvehicleteam setvehmaxspeed setvehweapon
        setvelocity setviewmodel setviewmodeldepthoffield setvisibletoall setvisibletoplayer setvisibletosquad
        setvolfog setwaitnode setwaitspeed setwargamedata setwaterdrops setwatersheeting setwaypoint
        setweaponammoclip setweaponammostock setwetness setyawspeed shellshock shoot shootblank shootturret shootup
        show showallparts showpart showscoreboard showtoplayer showviewmodel sightconetrace solid spawn spawnactor
        stalingradspawn startcameratween startcoverarrival startenginesound startfadingblur startfiring
        startignoringspotlight startpath startpoisoning startragdoll startrevive startscriptedanim starttanning
        starttraversearrival stopanimscripted stopburning stopenginesound stopfireweapon stopfiring
        stopignoringspotlight stoplocalsound stoplookat stoploopsound stoppoisoning stoprevive stoprumble
        stopshellshock stopshoot stopshootturret stopsound stopsounds stopuseanimtree stopuseturret stopusingturret
        suicide switchtooffhand switchtoweapon takeallweapons takeweapon teleport throwdownweapon throwgrenade
        toggleik trackscriptstate transmittargetname traversemode trimpathtoattack turretfiredisable
        turretfireenable unlink unlocklightvis unsetperk updatedmscores updateplayersightaccuracy updateprone
        updatescores uploadscore uploadtime useanimtree usebuttonpressed useby usecovernode usereacquirenode
        usetriggerrequirelookat useturret usevehicle vehforcematerialspeed vehgetmodel vibrate viewkick
        visionsetberserker visionsetlaststand visionsetlerpratio visionsetnaked visionsetnight visionsetvampire
        weaponlockfinalize weaponlockfree weaponlocknoclearance weaponlockstart weaponlocktargettooclose
        withinapproxpathdist
        """);

    private static readonly FrozenSet<string> Clients = Names("""
        abs absangleclamp180 acos angleclamp180 anglestoforward anglestoright anglestoup asin assert assertex
        assertmsg atan bullettrace bullettracer ceil clienthassnapshot closer combineangles cos deactivatereverb
        deletefakeent deletefx distance distance2d distancesquared enablewatersheetfx floor getarraykeys getbuscount
        getbusname getcurrentweapon getdebugdvar getdebugdvarfloat getdebugdvarint getdvar getdvarfloat getdvarint
        getent getentarray getentnum getknownlength getlocalclientangles getlocalclienteyepos getlocalclienthealth
        getlocalclientmaxhealth getlocalclientpos getlocalplayers getpersistentprofilevar getplaybacktime getplayers
        getrealtime getsoundvolume getsubstr getvisionsetnaked getwaterheight getweaponammoclip giveachievement
        hascollectible int iprintlnbold isads isalive isarray isdefined isstring isthrowinggrenade length
        lengthsquared line loadedfx loadfx max min playfx playfxontag playlocalsound playloopedfx playloopsound
        playrumbleonposition playsound playviewmodelfx pointonsegmentnearesttopoint precacherumble print print3d
        println randomfloat randomfloatrange randomint randomintrange resetsunlight setbusfadetime setbusvolume
        setclientdvar setdvarbool setfakeentorg setpersistentprofilevar setreverb setsoundpitch setsoundpitchrate
        setsoundvolume setsoundvolumerate setsunlight setvolfog sin soundplaying spawn spawnfakeent spawnfx
        spawnstruct splitargs sqrt startwatersheetfx stoplocalsound stoploopsound stopsound stopwatersheetfx
        structinfo syncsystemstates tan triggerfx uncruncharray updatedvarsfromprofile updategamerprofile vectordot
        vectorfromlinetopoint vectorlerp vectornormalize vectortoangles visionsetnaked waterplop
        """);
}
