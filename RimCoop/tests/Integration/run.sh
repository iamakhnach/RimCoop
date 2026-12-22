#!/usr/bin/env bash
# Two-process lockstep QA for RimCoop on macOS. Prints exactly one verdict line:
#   RESULT: PASS | RESULT: FAIL (<reasons>) | RESULT: TIMEOUT (<stage>)
#
# Usage (from Моды/RimCoop in the project folder):
#   tests/Integration/run.sh              build the QA DLL, run host + guest, score the logs
#   tests/Integration/run.sh --no-build   reuse src/RimCoop.Mod/bin/QA/net9.0
#   tests/Integration/run.sh --selftest   check that the scorer fails on known-bad logs (no game needed)
#   tests/Integration/run.sh --score DIR  score host.log/guest.log already in DIR
#   tests/Integration/run.sh --takeover  the host is killed mid-game; the guest continues its saved copy as host.
#   tests/Integration/run.sh --gravship  paired Odyssey flight, ritual, landing and multi-ship regression.
#   tests/Integration/run.sh --features   the same scenario plus the feature tour: every co-op feature (rituals, permits,
#                          bills, orders, world map...) used once through the game's own code, with all DLC
#   tests/Integration/run.sh --manual     for testing by hand: two games with every DLC in Russian, the host
#                          opens a lobby, the guest joins it; both stay open after the script ends
#   tests/Integration/run.sh --scenarios  the same scenario plus desync scenarios with every DLC (tests/Integration/Scenarios/QaScenarios.cs): fire, blood,
#                          filth, explosions, a raid, predators, illness, mental breaks, lightning, crops, taming,
#                          mechanitor, babies, slaves, and a sweep over every incident, game condition, creature,
#                          building, usable item or drug and ability of the base game and each DLC. Each step must
#                          pass without a resync and leave the same map on host and guest.
#                          QA_SCENARIOS=s-fire,s-biotech-items runs just those scenarios.
#   tests/Integration/run.sh --simulation [--scenarios] [--soak N]
#                          orders, pause, autosave, selected scenarios, reconnect and leave, without UI tours.
#   tests/Integration/run.sh --soak [N]   the same scenario plus N ticks (default 12000) at x3 without commands, which
#                          must pass without a single resync (raids, weather, illness, traders play out)
#
# Never touches your game install, saves or settings: the game is cloned with APFS copy-on-write
# (cp -c) into $QA_ROOT, and both instances use their own -savedatafolder profiles there.
# QA/games contains reusable game copies. Each QA/results/runs/<time> contains logs,
# screenshots, the verdict and the dedicated profiles of that run.
# Environment: QA_ROOT (default: QA in the project folder, next to Моды).
#              QA_TIMEOUT seconds for the whole scenario (default 900).
#              QA_STALL_SECONDS (default 240, 0 = off): a run whose game log goes silent or whose lockstep tick
#                stays frozen this long fails at once as "stalled", with stall.txt and stack samples in the run folder.
#              QA_KEEP_RUNS (default 10, 0 = keep everything): older runs lose profiles and big logs are gzipped.
#              The game is cloned once into QA/games (QA_GAMES) and both instances run from that one copy, also
#              when QA_ROOT points elsewhere: QA_ROOT only moves results and profiles.
#              QA_RTT_MS, QA_JITTER_MS: optional loopback frame delay for the paired simulation.
#              QA_EXPECT_LOCKSTEP_FAULT=checkpoint verifies both clocks stop on an injected fault; gap: the guest resumes after a resync;
#              digest: a forced digest difference ends in a resync and a desync report naming the first command with different RNG use.
#              QA_EXPECT_LOCKSTEP_FAULT=repair changes the guest for real (QA_INJECT=research|filth|settings|area|pawn).
#              QA_GUEST_ARCH=x86_64 runs the guest of the paired simulation under Rosetta (cross-architecture check).
#              QA_PORT loopback port (default 30513). Parallel runs also need distinct QA_ROOT folders.
#              QA_SAVE absolute path to a starting .rws fixture for the command/scenario/soak suites.
#              QA_HOST_ARGS extra host flags, e.g. "-rimcooplegacyfeeds" to measure the old observer feeds.
#              QA_GUEST_ARGS extra guest flags, e.g. "-rimcoopqadevexpect" (with QA_HOST_ARGS="-rimcoopqadeveveryone").
#              QA_MODS="packageId ..." other mods for both games, in load order (brrainz.harmony goes before the
#                game); their folders are found by packageId in the Steam Workshop folder and the game's Mods
#                folder and cloned into the test game. Example: QA_MODS="brrainz.harmony avilmask.commonsense"
#              QA_TRACE=full also logs every path, every job decision and the call site of every Rand
#                draw (slow; use it to find where host and guest differ once a run reports it).
#              QA_TRACE=off leaves the periodic state digests enabled without detailed traces.
set -uo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
QA_ROOT="${QA_ROOT:-$(cd "$ROOT/../.." && pwd)/QA}"
# One game copy for everything: the shared QA/games next to Моды, whatever QA_ROOT is. A different QA_ROOT
# only moves results and profiles; it never creates another copy of the game. QA_GAMES overrides it on purpose.
QA_GAMES="${QA_GAMES:-$(cd "$ROOT/../.." && pwd)/QA/games}"
QA_RESULTS="$QA_ROOT/results"
STEAM_GAME="$HOME/Library/Application Support/Steam/steamapps/common/RimWorld"
GAME_17="$QA_GAMES/RimWorld17"
RIMWORLD_APP="$GAME_17/RimWorld.app"
QA_ARGS="$*"
CURRENT_RUN=""
QA_TIMEOUT_SET="${QA_TIMEOUT:-}"
QA_TIMEOUT="${QA_TIMEOUT:-900}"
export QA_PORT="${QA_PORT:-30513}"
if [[ ! "$QA_PORT" =~ ^[0-9]{1,5}$ ]] || (( 10#$QA_PORT == 0 || 10#$QA_PORT > 65535 )); then
	echo "RESULT: FAIL (invalid QA_PORT)"
	exit 1
fi
PORT="$QA_PORT"
CODE=654321
EXPECTED_CHECKS="map-reroll map-preview-button dev-tools paused-order resume-after-pause grouped-designation grouped-build session-alive research-intercepted research-tab apparel-policy medical-field zone-designator float-order rejected-order-notice session-alive-after-ui native-storage-edit native-rename native-policy-new native-gizmo dialog-pending dialog-open dialog-tree-choice dialog-letter-choice dialog-name dialog-name-both dialog-quest-accept ability-cast caravan-form call-bed-owner job-order guest-reconnect guest-pause-notice stop-resumes-clock"
# --features: every co-op feature of protocols 40-41 used once by the guest (qa/QaFeatures.cs).
FEATURE_CHECKS="f-prisoner-mode f-animal-training f-animal-master f-storyteller f-devmode-off f-ideo-role f-ritual-start f-dryad-caste f-ideo-reform f-growth-moment f-gene-assembler f-psychic-ritual f-royal-permit f-surgery f-bill-on-pawn f-bill-reorder f-bill-paste f-gizmo-selection f-gear-drop f-gear-eat f-fire-at-ground f-storage-group f-forbid-button f-forbid-group f-storage-link f-plant-water f-mod-filter f-place-designator f-world-target-menu f-caravan-policy f-world-menu f-arrival-action f-shuttle-launch f-caravan-camp"
# QA_PACKS="royalty,ideology" (or "core" / "none" for the base game only) picks which DLC the test games load;
# unset means all five. Lets a run grow stage by stage: base game, +royalty, +ideology, ...
dlc_mods_lines() {
	local packs="${QA_PACKS:-royalty,ideology,biotech,anomaly,odyssey}" p out=""
	for p in ${packs//,/ }; do
		case "$p" in core|none|base) ;; *) out+="    <li>ludeon.rimworld.$p</li>"$'\n' ;; esac
	done
	printf '%s' "$out"
}
# Scenario sweeps of packs that are not loaded cannot run.
pack_loaded() { local packs=",${QA_PACKS:-royalty,ideology,biotech,anomaly,odyssey},"; [[ "$1" == core || "$packs" == *",$1,"* ]]; }

# --scenarios: desync scenarios (tests/Integration/Scenarios/QaScenarios.cs). Sweeps are named s-<pack>-<what>.
SCENARIO_CHECKS="s-fire s-explosion s-blood s-filth s-raid s-predator s-disease s-mental s-lightning s-crops s-tame-hunt s-mechanitor s-babies s-slaves s-install-race s-hauling s-roof-collapse s-dev-droppod"
pack_loaded biotech && SCENARIO_CHECKS+=" s-beam-target"
for _pack in core royalty ideology biotech anomaly odyssey ${QA_SWEEP_MOD:+mod}; do [[ "$_pack" == mod ]] || pack_loaded "$_pack" || continue; for _what in incidents conditions creatures buildings items abilities; do SCENARIO_CHECKS+=" s-$_pack-$_what"; done; done
# Checks the host writes about itself ("[RimCoop QA HOSTCHECK] <name> PASS|FAIL").
EXPECTED_HOST_CHECKS="host-autosave join-pause-notice dialog-host-pending dialog-host-presence dialog-host-resolved dialog-host-name dialog-host-name-both"
SIMULATION_ONLY=0

# ---- scorer -------------------------------------------------------------------------------------
# score HOST_LOG GUEST_LOG -> prints the verdict, returns 0 only on PASS.
score() {
	local host="$1" guest="$2" reasons=()
	[[ -s "$host" ]] || reasons+=("host log missing")
	[[ -s "$guest" ]] || reasons+=("guest log missing")
	if (( ${#reasons[@]} == 0 )); then
		local f
		for f in "$host" "$guest"; do
			local who; who=$(basename "$f" .log)
			grep -q '\[RimCoop\] Patch classes applied [0-9]*, empty 0, failed 0' "$f" || reasons+=("$who: patches not all applied")
			grep -q 'Patch class .* could not be applied' "$f" && reasons+=("$who: patch error")
			grep -q 'Slow receiver\|Guest rejected' "$f" && reasons+=("$who: connection dropped")
		done
		grep -q '\[RimCoop\] Lockstep resumed at tick' "$host" || reasons+=("host never resumed lockstep")
		grep -q '\[RimCoop\] Lockstep client ready at tick' "$guest" || reasons+=("guest never became ready")
		grep -q 'DESYNC at tick' "$host" && reasons+=("host reported DESYNC")
		# A host save changes the game (RimWorld drops stale entries while writing); the guest must repeat it.
		if grep -q 'QA AUTOSAVE\] queued' "$host" && ! grep -q "Repeated the host's save" "$guest"; then reasons+=("guest did not repeat the host's save"); fi
		grep -q '\[RimCoop QA DONE\]' "$guest" || reasons+=("guest scenario did not finish")
		# A map variant picked by the guest must give the host the same map preview (terrain and rock hash).
		local hr gr
		hr=$(grep -o 'QA REROLL HOST\] .*' "$host" | sed 's/QA REROLL HOST\] //' | sort)
		gr=$(grep -o 'QA REROLL CLIENT\] .*' "$guest" | sed 's/QA REROLL CLIENT\] //' | sort)
		if (( ! SIMULATION_ONLY )); then
			if [[ -z "$hr" || -z "$gr" ]]; then reasons+=("map reroll hash missing (host '${hr:0:60}', guest '${gr:0:60}')")
			elif [[ "$hr" != "$gr" ]]; then reasons+=("map reroll differs: host '${hr:0:90}' guest '${gr:0:90}'"); fi
		fi
		local name
		for name in $EXPECTED_CHECKS; do
			if grep -q "\[RimCoop QA CHECK\] $name PASS" "$guest"; then :
			elif grep -q "\[RimCoop QA CHECK\] $name FAIL" "$guest"; then reasons+=("check $name failed")
			else reasons+=("check $name missing"); fi
		done
		# Checks whose names are only known while the game runs (ui-monkey-<state>) must not fail either.
		local dyn; dyn=$(grep -o '\[RimCoop QA CHECK\] ui-monkey-[^ ]* FAIL' "$guest" | head -3 | sed 's/.*CHECK\] //;s/ FAIL//' | tr '\n' ' ')
		[[ -z "$dyn" ]] || reasons+=("monkey states failed: $dyn")
		for name in $EXPECTED_HOST_CHECKS; do
			if grep -q "\[RimCoop QA HOSTCHECK\] $name PASS" "$host"; then :
			elif grep -q "\[RimCoop QA HOSTCHECK\] $name FAIL" "$host"; then reasons+=("host check $name failed")
			else reasons+=("host check $name missing"); fi
		done
		# Every command the guest applied must have been applied by the host at the same tick with
		# the same result (both sides log CMDRESULT with -rimcoopcmdtrace).
		local h g
		h=$(grep -o 'CMDRESULT HOST\] .*' "$host" | sed 's/CMDRESULT HOST\] //' | sort)
		g=$(grep -o 'CMDRESULT CLIENT\] .*' "$guest" | sed 's/CMDRESULT CLIENT\] //' | sort)
		[[ -n "$g" ]] || reasons+=("guest applied no commands")
		# State oracle: every digest the guest computed must equal the host's digest for that tick.
		local hd gd
		hd=$(grep -o 'DIGEST HOST\] tick=[0-9]* rand=[^ ]* map=[^ ]* pawns=[^ ]* things=[0-9]*' "$host" | sed 's/DIGEST HOST\] //;s/ rand=[^ ]*//' | sort)
		gd=$(grep -o 'DIGEST CLIENT\] tick=[0-9]* rand=[^ ]* map=[^ ]* pawns=[^ ]* things=[0-9]*' "$guest" | sed 's/DIGEST CLIENT\] //;s/ rand=[^ ]*//' | sort)
		local dcount; dcount=$(printf '%s' "$gd" | grep -c . || true)
		(( dcount >= 10 )) || reasons+=("guest reported only $dcount digests")
		local dmiss; dmiss=$(comm -13 <(printf '%s\n' "$hd") <(printf '%s\n' "$gd") | grep . | head -2)
		[[ -z "$dmiss" ]] || reasons+=("digest differs: ${dmiss//$'\n'/ | }")
		digest_coverage "$hd" "$gd"
		# Feature tour: every peer describes each result ("QA FSTATE"); the host's description must be identical.
		if [[ "${QA_FOCUSED:-0}" == 1 && "${QA_SCENARIOS:-}" == s-install-race ]]; then
			local install_host install_guest
			install_host=$(grep -o '\[RimCoop QA INSTALL\] .*loaded=True' "$host")
			install_guest=$(grep -o '\[RimCoop QA INSTALL\] .*loaded=True' "$guest")
			[[ -n "$install_host" && "$install_host" == "$install_guest" ]] || reasons+=("install blueprint checkpoint was not verified on both clients")
		fi
		if [[ "${QA_FOCUSED:-0}" == 1 ]]; then
			local operation="" target_host target_guest
			case "${QA_SCENARIOS:-}" in
				s-beam-target) operation=BEAM ;;
				s-wild-spawn) operation=PLANT ;;
				s-camp-wander) operation=CAMP ;;
				s-id-deathrest) operation=THINGID ;;
				s-roof-collapse)
					if [[ "${QA_HOST_ARGS:-}" == *-rimcooprooftrace* || "${QA_GUEST_ARGS:-}" == *-rimcooprooftrace* ]]; then operation=BLAST; fi ;;
			esac
			if [[ -n "$operation" ]]; then
				if [[ "$operation" == CAMP ]]; then
					target_host=$(grep -o 'QA CAMP\] .*' "$host")
					target_guest=$(grep -o 'QA CAMP\] .*' "$guest")
				else
					target_host=$(grep -o "QA $operation HOST\] .*" "$host" | sed 's/^[^]]*] //')
					target_guest=$(grep -o "QA $operation CLIENT\] .*" "$guest" | sed 's/^[^]]*] //')
				fi
				if [[ "$operation" == THINGID ]]; then
					# JIT inlining can remove different stack frames on the two peers.
					target_host=$(printf '%s\n' "$target_host" | sed 's/ via=.*//')
					target_guest=$(printf '%s\n' "$target_guest" | sed 's/ via=.*//')
				fi
				[[ -n "$target_host" && "$target_host" == "$target_guest" ]] || reasons+=("$operation traces missing or different")
			fi
		fi
		local hf gf fmiss
		# Scenarios: every peer describes the map after each step ("QA SCENSTATE"); the host's line must be identical.
		local hs smiss
		hs=$(grep -o 'QA SCENSTATE\] .*' "$host" | sort)
		smiss=$(grep -o 'QA SCENSTATE\] .*' "$guest" | grep -vxFf <(printf '%s\n' "$hs") | sed 's/QA SCENSTATE\] //' | head -2)
		if [[ -n "$smiss" ]]; then
			# The first things that differ in that step (id:def@x,z x stack hp ...), host first.
			local sstep="${smiss%% *}" sdiff
			sdiff=$(diff <(grep -o "QA SCENDETAIL\] $sstep .*" "$host" | head -1 | cut -d' ' -f3- | tr ';' '\n') \
				<(grep -o "QA SCENDETAIL\] $sstep .*" "$guest" | head -1 | cut -d' ' -f3- | tr ';' '\n') | grep '^[<>]' | head -6 | tr '\n' ' ')
			reasons+=("scenario $sstep: things differ (host <, guest >): ${sdiff:-no detail}")
		fi
		[[ -z "$smiss" ]] || reasons+=("scenario state differs on the host (first: ${smiss//$'\n'/ | }; host had: $(grep -o "QA SCENSTATE\] ${smiss%% *} .*" "$host" | head -1 | sed 's/QA SCENSTATE\] //'))")
		hf=$(grep -o 'QA FSTATE\] .*' "$host" | sort)
		gf=$(grep -o 'QA FSTATE\] .*' "$guest" | sort)
		if [[ -n "$gf" ]]; then
			# In the guest's order, so the first line named is where host and guest went apart.
			fmiss=$(grep -o 'QA FSTATE\] .*' "$guest" | grep -vxFf <(printf '%s\n' "$hf") | sed 's/QA FSTATE\] //' | head -2)
			[[ -z "$fmiss" ]] || reasons+=("feature state differs on the host (first: ${fmiss//$'\n'/ | }; host had: $(grep -o "QA FSTATE\] ${fmiss%% *} .*" "$host" | head -1 | sed 's/QA FSTATE\] //'))")
		fi
		if [[ -n "$g" ]]; then
			local missing; missing=$(comm -13 <(printf '%s\n' "$h") <(printf '%s\n' "$g") | head -3)
			[[ -z "$missing" ]] || reasons+=("command results differ: ${missing//$'\n'/ | }")
		fi
	fi
	if (( ${#reasons[@]} == 0 )); then echo "RESULT: PASS"; return 0; fi
	local joined; joined=$(printf '%s; ' "${reasons[@]}"); echo "RESULT: FAIL (${joined%; })"
	explain_desync "$host" "$guest"
	return 1
}

# Count identical checkpoints and the longest uninterrupted run, even across a test with reconnects.
digest_coverage() {
	awk '
		FNR == NR { host[$0] = 1; next }
		host[$0] { split($1, entry, "="); ticks[entry[2] + 0] = 1 }
		END {
			for (tick in ticks) {
				tick += 0; count++;
				if ((tick - 60) in ticks) continue
				end = tick
				while ((end + 60) in ticks) end += 60
				if (!found || end - tick > bestEnd - bestStart || (end - tick == bestEnd - bestStart && tick < bestStart)) {
					found = 1; bestStart = tick; bestEnd = end
				}
			}
			if (found) printf "Digests: %d equal samples, longest continuous interval %d ticks (%d–%d at 60-tick spacing)\n", count, bestEnd - bestStart, bestStart, bestEnd
		}' <(printf '%s\n' "$1") <(printf '%s\n' "$2")
}

# Diagnostic only: tick rate against single player and traffic, from the QA PERF lines (10 s windows
# while lockstep runs). Never changes the verdict.
perf_summary() {
	local host="$1" guest="$2" who f
	for who in HOST CLIENT; do
		f="$host"; [[ $who == CLIENT ]] && f="$guest"
		grep -o "QA PERF $who\] .*" "$f" | awk -v who="$who" '
			{ for (i = 1; i <= NF; i++) { split($i, kv, "="); v[kv[1]] = kv[2] }
			  if (v["steady"] != "1") { skipped++; next }
			  if (v["speed"] == "Paused" || v["expected"] + 0 <= 0) next
			  n++; r = v["tps"] / v["expected"]; sum += r; if (n == 1 || r < min) min = r
			  split(v["frameMs"], fm, "/"); fsum += fm[1]; s += v["sentKBs"]; rc += v["recvKBs"]
			  if ("guestLagTicks" in v) { split(v["guestLagTicks"], lg, "/"); lagn++; lags += lg[1]; if (lg[2] + 0 > lagmax) lagmax = lg[2] + 0 } }
			END { if (n == 0) { printf "Perf %s: no steady samples (%d with joins/transfers skipped)\n", who, skipped; exit }
			      printf "Perf %s: %d steady samples (%d with joins/transfers skipped), tick rate %.0f%% of single player (min %.0f%%), frame %.1f ms, sent %.1f KB/s, received %.1f KB/s\n", who, n, skipped, 100 * sum / n, 100 * min, fsum / n, s / n, rc / n
			      if (lagn > 0) printf "Perf %s: guest trails the host by %.0f ticks on average, %d at most (its screen shows the same game that much later)\n", who, lags / lagn, lagmax }'
	done
}

# QA_UIWRITES=1: every game method that changed saved state outside a tick, with its call count and
# the first caller chain, written to uiwrites.txt next to the logs; the summary names the busiest.
uiwrite_report() {
	local run="$1" who f role
	grep -q 'QA UIWRITE\] probe' "$run/host.log" 2>/dev/null || return 0
	: > "$run/uiwrites.txt"
	for who in host guest; do
		f="$run/$who.log"; role=HOST; [[ $who == guest ]] && role=CLIENT
		grep -o "QA UIWRITE\] probe.*" "$f" | head -1 | sed "s/^/$who: /" >> "$run/uiwrites.txt"
		perl -ne 'if (/QA UIWRITES '"$role"'\] tick=\d+ (.*)/) { $last = $1 } if (/QA UIWRITE '"$role"'\] first (\S+) tick=(\d+) via (.*)/) { $via{$1} = "tick $2 via $3" }
			END { my %n = map { /^(.*)=(\d+)$/ ? ($1, $2) : () } split / /, $last; $n{$_} //= 1 for keys %via;
			      for my $m (sort { $n{$b} <=> $n{$a} } keys %n) { print "'"$who"' $n{$m}x $m  ($via{$m})\n" } }' "$f" >> "$run/uiwrites.txt"
	done
	echo "UI writes: $(grep -c '^host ' "$run/uiwrites.txt") methods on the host, $(grep -c '^guest ' "$run/uiwrites.txt") on the guest changed game state outside a tick (all in $run/uiwrites.txt); busiest:"
	grep '^\(host\|guest\) ' "$run/uiwrites.txt" | sort -t' ' -k2,2nr | head -12 | cut -c1-230 | sed 's/^/  /'
}

# Diagnostic only: the first tick, among ticks both peers simulated, where host and guest drew a
# different number of Rand values or from different call sites, and how the two sequences differ.
# Batches resynchronize Rand, so such a tick often does not change the verdict - but it is a desync
# waiting to happen.
rand_report() {
	local host="$1" guest="$2" rt
	grep -q 'QA RANDSITES HOST' "$host" && grep -q 'QA RANDSITES CLIENT' "$guest" || return 0
	rt=$(join <(grep -o 'QA RANDSITES HOST\] tick=[0-9]* n=[^ ]* h=[^ ]*' "$host" | sed 's/.*tick=//' | sort -k1,1 -u) \
	          <(grep -o 'QA RANDSITES CLIENT\] tick=[0-9]* n=[^ ]* h=[^ ]*' "$guest" | sed 's/.*tick=//' | sort -k1,1 -u) \
		| awk '$2 != $4 || $3 != $5 {print $1}' | sort -n | head -1)
	if [[ -z "$rt" ]]; then echo "Rand: host and guest drew the same values on every shared tick"; return 0; fi
	echo "Rand: first tick with different draws: $rt (host < > guest):"
	if ! grep -q "QA RANDDUMP HOST\] tick=$rt [^ ]" "$host"; then
		echo "  counts differ; rerun with QA_TRACE=full to see which functions drew them"
		join <(grep -o 'QA RANDSITES HOST\] tick=[0-9]* n=[^ ]*' "$host" | sed 's/.*tick=//' | sort -k1,1 -u) <(grep -o 'QA RANDSITES CLIENT\] tick=[0-9]* n=[^ ]*' "$guest" | sed 's/.*tick=//' | sort -k1,1 -u) | awk -v t="$rt" '$1 == t {print "  host " $2 ", guest " $3}'
		return 0
	fi
	diff <(grep -o "QA RANDDUMP HOST\] tick=$rt .*" "$host" | head -1 | sed 's/.*tick=[0-9]* //' | perl -pe 's/ \| /\n/g; s/^[0-9]*@//mg') \
	     <(grep -o "QA RANDDUMP CLIENT\] tick=$rt .*" "$guest" | head -1 | sed 's/.*tick=[0-9]* //' | perl -pe 's/ \| /\n/g; s/^[0-9]*@//mg') \
		| grep '^[<>]' | head -12 | sed 's/^/  /'
}

# On a digest mismatch, prints which parts of the state differ at the first mismatching tick
# (needs -rimcoopdigestparts lines in both logs). Diagnostic only; never changes the verdict.
explain_desync() {
	local host="$1" guest="$2" t
	t=$(grep -o 'DESYNC at tick [0-9]*' "$host" | head -1 | grep -o '[0-9]*$')
	if [[ -z "$t" ]]; then
		t=$(comm -13 <(grep -o 'DIGEST HOST\] tick=[0-9]* rand=[^ ]* map=[^ ]* pawns=[^ ]*' "$host" | sed 's/DIGEST HOST\] //;s/ rand=[^ ]*//' | sort) \
			<(grep -o 'DIGEST CLIENT\] tick=[0-9]* rand=[^ ]* map=[^ ]* pawns=[^ ]*' "$guest" | sed 's/DIGEST CLIENT\] //;s/ rand=[^ ]*//' | sort) \
			| grep -o '^tick=[0-9]*' | grep -o '[0-9]*' | sort -n | head -1)
	fi
	[[ -n "$t" ]] || return 0
	local hp gp
	hp=$(grep -o "DIGESTPARTS HOST\] tick=$t | .*" "$host" | head -1)
	gp=$(grep -o "DIGESTPARTS CLIENT\] tick=$t | .*" "$guest" | head -1)
	if [[ -z "$hp" || -z "$gp" ]]; then echo "Desync details: no DIGESTPARTS lines for tick $t"; return 0; fi
	echo "Desync details at tick $t (host < > guest):"
	diff <(printf '%s\n' "${hp#*] }" | perl -pe 's/ \| /\n/g; s/;/\n/g') <(printf '%s\n' "${gp#*] }" | perl -pe 's/ \| /\n/g; s/;/\n/g') \
		| grep '^[<>]' | head -40 | sed 's/^/  /'
	# The very first job decision that differs since the guest joined (any pawn): what the peers decided
	# differently and when, usually long before the 60-tick digest notices it.
	local ready; ready=$(grep -o 'Lockstep client ready at tick [0-9]*' "$guest" | head -1 | grep -o '[0-9]*$')
	if [[ -n "$ready" ]] && grep -q 'QA JOB HOST' "$host"; then
		echo "First differing job decisions after the guest joined at tick $ready (host < > guest):"
		diff <(grep -o 'QA JOB HOST\] .*' "$host" | sed 's/QA JOB HOST\] //' | awk -v t="$t" -v r="$ready" '{split($1,a,"="); if (a[2] <= t && a[2] > r) print}') \
		     <(grep -o 'QA JOB CLIENT\] .*' "$guest" | sed 's/QA JOB CLIENT\] //' | awk -v t="$t" -v r="$ready" '{split($1,a,"="); if (a[2] <= t && a[2] > r) print}') \
			| grep '^[<>]' | head -6 | sed 's/^/  /'
	fi
	# Wild plant spawn attempts: the first cell the peers judged differently, with every input.
	if [[ -n "$ready" ]] && grep -q 'QA PLANT HOST' "$host"; then
		local pl; pl=$(diff <(grep -o 'QA PLANT HOST\] .*' "$host" | sed 's/QA PLANT HOST\] //' | awk -v t="$t" -v r="$ready" '{split($1,a,"="); if (a[2] <= t && a[2] > r) print}') \
		                <(grep -o 'QA PLANT CLIENT\] .*' "$guest" | sed 's/QA PLANT CLIENT\] //' | awk -v t="$t" -v r="$ready" '{split($1,a,"="); if (a[2] <= t && a[2] > r) print}') \
			| grep '^[<>]' | head -4)
		[[ -n "$pl" ]] && { echo "First wild plant attempt judged differently (host < > guest):"; printf '%s\n' "$pl" | sed 's/^/  /'; }
	fi
	# Mood updates: the first colonist mood the peers computed differently, with its thoughts.
	if [[ -n "$ready" ]] && grep -q 'QA MOOD HOST' "$host"; then
		local md; md=$(diff <(grep -o 'QA MOOD HOST\] .*' "$host" | sed 's/QA MOOD HOST\] //' | awk -v t="$t" -v r="$ready" '{split($1,a,"="); if (a[2] <= t && a[2] > r) print}') \
		                <(grep -o 'QA MOOD CLIENT\] .*' "$guest" | sed 's/QA MOOD CLIENT\] //' | awk -v t="$t" -v r="$ready" '{split($1,a,"="); if (a[2] <= t && a[2] > r) print}') \
			| grep '^[<>]' | head -2)
		[[ -n "$md" ]] && { echo "First mood update computed differently (host < > guest):"; printf '%s\n' "$md" | cut -c1-600 | sed 's/^/  /'; }
	fi
	# First tick whose Rand call sites differ (count and hash per tick), and where the two sequences part.
	if grep -q 'QA RANDSITES HOST' "$host"; then
		local rt; rt=$(diff <(grep -o 'QA RANDSITES HOST\] tick=[0-9]* n=[^ ]* h=[^ ]*' "$host" | sed 's/QA RANDSITES HOST\] //' | awk -v t="$t" -v r="$ready" '{split($1,a,"="); if (a[2] <= t && a[2] > r) print}') \
		                <(grep -o 'QA RANDSITES CLIENT\] tick=[0-9]* n=[^ ]* h=[^ ]*' "$guest" | sed 's/QA RANDSITES CLIENT\] //' | awk -v t="$t" -v r="$ready" '{split($1,a,"="); if (a[2] <= t && a[2] > r) print}') \
			| grep '^[<>]' | head -1 | grep -o 'tick=[0-9]*' | grep -o '[0-9]*')
		if [[ -n "$rt" ]]; then
			echo "First tick with different Rand use: $rt (host $(grep -o "QA RANDSITES HOST\] tick=$rt n=[0-9]*" "$host" | head -1 | sed 's/.*n=//') draws, guest $(grep -o "QA RANDSITES CLIENT\] tick=$rt n=[0-9]*" "$guest" | head -1 | sed 's/.*n=//'))"
			grep -q "QA RANDDUMP HOST\] tick=$rt [^ ]" "$host" || echo "  rerun with QA_TRACE=full to see which functions drew them"
			diff <(grep -o "QA RANDDUMP HOST\] tick=$rt .*" "$host" | head -1 | sed 's/.*tick=[0-9]* //' | perl -pe 's/ \| /\n/g') \
			     <(grep -o "QA RANDDUMP CLIENT\] tick=$rt .*" "$guest" | head -1 | sed 's/.*tick=[0-9]* //' | perl -pe 's/ \| /\n/g') \
				| grep '^[<>]' | head -12 | sed 's/^/  /'
		fi
	fi
	# Paths of the pawns that differ, over the last 600 ticks: same request with another path means the
	# path finder itself is not deterministic; different requests mean the pawn diverged before.
	local id
	grep -q 'QA PATH HOST' "$host" || return 0
	for id in $(diff <(printf '%s\n' "${hp#*] }" | perl -pe 's/ \| /\n/g; s/;/\n/g') <(printf '%s\n' "${gp#*] }" | perl -pe 's/ \| /\n/g; s/;/\n/g') | grep '^[<>]' | grep -o '[0-9][0-9]*@' | tr -d '@' | sort -u | head -3); do
		echo "Paths of pawn $id before tick $t (host < > guest):"
		diff <(grep -o "QA PATH HOST\] tick=[0-9]* pawn=$id .*" "$host" | sed 's/QA PATH HOST\] //' | awk -v t="$t" '{split($1,a,"="); if (a[2] <= t && a[2] > t - 600) print}') \
		     <(grep -o "QA PATH CLIENT\] tick=[0-9]* pawn=$id .*" "$guest" | sed 's/QA PATH CLIENT\] //' | awk -v t="$t" '{split($1,a,"="); if (a[2] <= t && a[2] > t - 600) print}') \
			| grep '^[<>]' | head -8 | sed 's/^/  /'
	done
}

# Feeds known-bad logs to the scorer; each must FAIL, and one good pair must PASS.
selftest() {
	local d; d=$(mktemp -d)
	local good_host='[RimCoop] Patch classes applied 28, empty 0, failed 0.
[RimCoop] Lockstep resumed at tick 700.
[RimCoop QA CMDRESULT HOST] tick=760 action=Draft pawn=5 result=ok
[RimCoop QA REROLL HOST] tile=12,0 variant=3 cells=62500 hash=0badf00d'
	for n in $EXPECTED_HOST_CHECKS; do good_host+=$'\n'"[RimCoop QA HOSTCHECK] $n PASS x"; done
	local good_guest_digests="" good_host_digests="" t
	for t in 60 120 180 240 300 360 420 480 540 600; do
		good_host_digests+="[RimCoop QA DIGEST HOST] tick=$t rand=1:2 map=0/250x250/pawns=3 pawns=ABC$t things=100"$'\n'
		good_guest_digests+="[RimCoop QA DIGEST CLIENT] tick=$t rand=9:9 map=0/250x250/pawns=3 pawns=ABC$t things=100"$'\n'
	done
	local good_guest='[RimCoop] Patch classes applied 28, empty 0, failed 0.
[RimCoop] Lockstep client ready at tick 700.
[RimCoop QA CMDRESULT CLIENT] tick=760 action=Draft pawn=5 result=ok
[RimCoop QA REROLL CLIENT] tile=12,0 variant=3 cells=62500 hash=0badf00d'
	if [[ "${QA_FOCUSED:-0}" == 1 && "${QA_SCENARIOS:-}" == s-install-race ]]; then
		local install='[RimCoop QA INSTALL] checkpoint 2 tick=900 heater=100 blueprint=102 loaded=True'
		good_host+=$'\n'"$install"
		good_guest+=$'\n'"$install"
	fi
	if [[ "${QA_FOCUSED:-0}" == 1 && "${QA_SCENARIOS:-}" == s-wild-spawn ]]; then
		good_host+=$'\n'"[RimCoop QA PLANT HOST] tick=900 cell=1,2 ok=1 plantAfter=Plant_Grass#100"
		good_guest+=$'\n'"[RimCoop QA PLANT CLIENT] tick=900 cell=1,2 ok=1 plantAfter=Plant_Grass#100"
	fi
	if [[ "${QA_FOCUSED:-0}" == 1 && "${QA_SCENARIOS:-}" == s-camp-wander ]]; then
		local camp='[RimCoop QA CAMP] tick=900 checkpoint=1 final=p1@1,2 job=GotoWander'
		good_host+=$'\n'"$camp"
		good_guest+=$'\n'"$camp"
	fi
	if [[ "${QA_FOCUSED:-0}" == 1 && "${QA_SCENARIOS:-}" == s-id-deathrest ]]; then
		good_host+=$'\n'"[RimCoop QA THINGID HOST] tick=900 checkpoint=1 id=100 shared=True via=Thing.PostMake"
		good_guest+=$'\n'"[RimCoop QA THINGID CLIENT] tick=900 checkpoint=1 id=100 shared=True via=Thing.PostMake"
	fi
	if [[ "${QA_FOCUSED:-0}" == 1 && "${QA_SCENARIOS:-}" == s-beam-target ]]; then
		good_host+=$'\n'"[RimCoop QA BEAM HOST] tick=900 source=1,2 aim=3,4 resolved=3,4 valid=True"
		good_guest+=$'\n'"[RimCoop QA BEAM CLIENT] tick=900 source=1,2 aim=3,4 resolved=3,4 valid=True"
	fi
	if [[ "${QA_FOCUSED:-0}" == 1 && "${QA_SCENARIOS:-}" == s-roof-collapse &&
		( "${QA_HOST_ARGS:-}" == *-rimcooprooftrace* || "${QA_GUEST_ARGS:-}" == *-rimcooprooftrace* ) ]]; then
		good_host+=$'\n'"[RimCoop QA BLAST HOST] tick=900 roofQueue=1,2;1,3"
		good_guest+=$'\n'"[RimCoop QA BLAST CLIENT] tick=900 roofQueue=1,2;1,3"
	fi
	local checks=""; local n; for n in $EXPECTED_CHECKS; do checks+="[RimCoop QA CHECK] $n PASS x"$'\n'; done
	printf '%s\n%s' "$good_host" "$good_host_digests" > "$d/host.log"; printf '%s\n%s%s[RimCoop QA DONE]\n' "$good_guest" "$good_guest_digests" "$checks" > "$d/guest.log"
	local ok=1
	score "$d/host.log" "$d/guest.log" > /dev/null || { echo "selftest: good logs did not pass"; ok=0; }
	bad() { # name, sed expression applied to guest or host
		cp "$d/host.log" "$d/h.log"; cp "$d/guest.log" "$d/g.log"
		eval "$2"
		if score "$d/h.log" "$d/g.log" > /dev/null; then echo "selftest: '$1' was scored PASS"; ok=0; fi
	}
	bad "desync"           'echo "[RimCoop] DESYNC at tick 840" >> "$d/h.log"'
	bad "failed check"     'sed -i.bak "/QA CHECK/s/ PASS/ FAIL/" "$d/g.log"'
	bad "missing check"    'sed -i.bak "/QA CHECK/d" "$d/g.log"'
	bad "not finished"     'sed -i.bak "/QA DONE/d" "$d/g.log"'
	bad "result mismatch"  'sed -i.bak "s/result=ok/result=Pawn refused/" "$d/g.log"'
	bad "patch failure"    'sed -i.bak "s/failed 0/failed 1/" "$d/h.log"'
	bad "empty guest"      ': > "$d/g.log"'
	bad "digest mismatch"  'sed -i.bak "s/pawns=ABC300 things=100/pawns=XYZ300 things=100/" "$d/g.log"'
	bad "too few digests"  'sed -i.bak "/DIGEST CLIENT/d" "$d/g.log"'
	bad "dropped"          'echo "[RimCoop] Guest rejected: Slow receiver" >> "$d/h.log"'
	if [[ -n "$EXPECTED_HOST_CHECKS" ]]; then
		bad "host check fail" 'sed -i.bak "/QA HOSTCHECK/s/ PASS/ FAIL/" "$d/h.log"'
		bad "host check gone" 'sed -i.bak "/HOSTCHECK/d" "$d/h.log"'
	fi
	if [[ "${QA_FOCUSED:-0}" == 1 && "${QA_SCENARIOS:-}" == s-install-race ]]; then
		bad "install checkpoint missing" 'sed -i.bak "/QA INSTALL/d" "$d/h.log"'
	fi
	if (( ! SIMULATION_ONLY )); then bad "map reroll differs" 'sed -i.bak "s/hash=0badf00d/hash=12345678/" "$d/g.log"'; fi
	bad "feature state"    'echo "[RimCoop QA FSTATE] f-x guest-only" >> "$d/g.log"; echo "[RimCoop QA FSTATE] f-x host" >> "$d/h.log"'
	bad "scenario state"   'echo "[RimCoop QA SCENSTATE] s-x guest-only" >> "$d/g.log"; echo "[RimCoop QA SCENSTATE] s-x host" >> "$d/h.log"'
	bad "save not repeated" 'echo "[RimCoop QA AUTOSAVE] queued at tick 900" >> "$d/h.log"'
	rm -rf "$d"
	if (( ok )); then echo "RESULT: PASS (scorer selftest)"; return 0; fi
	echo "RESULT: FAIL (scorer selftest)"; return 1
}

# ---- runner -------------------------------------------------------------------------------------
PIDS=()
QA_INSTANCE_LOCK=""
reserve_game_instances() {
	local lock="/tmp/rimcoop-qa-instances-$UID"
	if ! mkdir "$lock" 2>/dev/null; then
		echo "RESULT: FAIL (another RimCoop game run holds $lock)"
		return 1
	fi
	QA_INSTANCE_LOCK="$lock"
	check_game_slot 0
}

check_game_slot() {
	local limit="$1" count
	count=$(ps -axo comm= | awk '/\/RimWorld(Mac)?\.app\/Contents\/MacOS\// { n++ } END { print n+0 }')
	if (( count > limit )); then
		echo "RESULT: FAIL ($count RimWorld instances already running, launch would exceed the QA limit)"
		return 1
	fi
}

cleanup() {
	local p
	for p in "${PIDS[@]:-}"; do [[ -n "$p" ]] && kill "$p" 2>/dev/null; done
	sleep 1
	# A game that ignores SIGTERM (a hung main thread) must not outlive the run and block the next one.
	for p in "${PIDS[@]:-}"; do [[ -n "$p" ]] && kill -0 "$p" 2>/dev/null && kill -9 "$p" 2>/dev/null; done
	[[ -z "${QA_AWAKE_PID:-}" ]] || kill "$QA_AWAKE_PID" 2>/dev/null
	return 0
}
# Disk hygiene. The games are cloned once into QA/games; a run only needs its logs and verdict afterwards.
# Always dropped when a run ends: shader and texture caches, the hardware profile.
# Runs older than the newest QA_KEEP_RUNS (default 10) also lose their profiles (saves, configs; the desync
# logs under RimCoop/Logs stay) and their bigger logs are gzipped. QA_KEEP_RUNS=0 disables the pruning.
prune_runs() {
	local keep="${QA_KEEP_RUNS:-10}" runs="$QA_RESULTS/runs" r n=0 prof
	[[ -d "$runs" ]] || return 0
	[[ -n "${CURRENT_RUN:-}" && -d "$CURRENT_RUN/profiles" ]] && rm -rf "$CURRENT_RUN"/profiles/*/ShaderCache "$CURRENT_RUN"/profiles/*/TextureCache "$CURRENT_RUN"/profiles/*/HardwareProfile 2>/dev/null
	(( keep > 0 )) || return 0
	while IFS= read -r r; do
		n=$((n + 1)); (( n > keep )) || continue
		[[ -f "$r/.pruned" ]] && continue
		for prof in "$r"/profiles/*; do
			[[ -d "$prof" ]] || continue
			find "$prof" -mindepth 1 -maxdepth 1 ! -name RimCoop -exec rm -rf {} + 2>/dev/null
			[[ -d "$prof/RimCoop" ]] && find "$prof/RimCoop" -mindepth 1 -maxdepth 1 ! -name Logs -exec rm -rf {} + 2>/dev/null
		done
		rm -f "$r"/fixture.rws 2>/dev/null
		find "$r" -maxdepth 1 -type f \( -name '*.log' -o -name '*.txt' \) -size +1M ! -name result.txt -exec gzip -f {} + 2>/dev/null
		: > "$r/.pruned"
	done < <(ls -1d "$runs"/*/ 2>/dev/null | sed "s:/\$::" | sort -r)
}
# Every run leaves one line in QA/results/history.txt, whatever the verdict.
record() {
	cleanup
	[[ -z "$QA_INSTANCE_LOCK" ]] || rmdir "$QA_INSTANCE_LOCK"
	prune_runs
	[[ -n "$CURRENT_RUN" && -f "$CURRENT_RUN/result.txt" ]] || return 0
	local verdict; verdict=$(grep -o 'RESULT: .*' "$CURRENT_RUN/result.txt" | tail -1)
	printf '%s\t%s\t%s\t%s\n' "$(date '+%Y-%m-%d %H:%M')" "${QA_ARGS:-(default)}" "${verdict:-RESULT: none (stopped)}" "$CURRENT_RUN" >> "$QA_RESULTS/history.txt"
}
trap record EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

# Latest lockstep tick a game logged ("[RimCoop QA LOCKSTEP HOST|CLIENT] tick=N").
last_tick() { sed 's/\x1b\[[0-9;]*m//g' "$1" 2>/dev/null | grep -a 'QA LOCKSTEP' | tail -1 | sed -n 's/.*tick=\([0-9]*\).*/\1/p'; }

# A run that stops advancing is reported as a stall within QA_STALL_SECONDS (default 240) instead of waiting
# for the whole QA_TIMEOUT. Two signals: a game log that stops growing while the process lives (hung main
# thread), and a lockstep tick that stays the same while the log keeps growing (stuck save, load or barrier).
# QA_STALL_SECONDS=0 turns the detector off. The first stall also saves a stack sample of each game.
stall_report() { # tag logfile pid
	local tag="$1" log="$2" pid="$3" dir="${LOG_DIR:-}"
	echo "STALL: $tag" | tee -a "${dir:-/dev/null}/stall.txt" >&2
	[[ -n "$dir" ]] || return 0
	local f g p
	for f in "$dir"/host.log "$dir"/guest.log; do
		[[ -f "$f" ]] || continue
		g=$(basename "$f" .log)
		echo "  $g: last tick $(last_tick "$f"), last line: $(tail -1 "$f" | sed 's/\x1b\[[0-9;]*m//g' | cut -c1-200)" | tee -a "$dir/stall.txt" >&2
	done
	for f in "$dir"/host.log "$dir"/guest.log; do
		[[ -f "$f" ]] || continue
		if sed 's/\x1b\[[0-9;]*m//g' "$f" | grep -a 'QA ONGUI' | tail -3 | grep -aq 'repaints=0'; then
			echo "  $(basename "$f" .log): the window is not repainting (covered, minimized or on another Space): the game then does not run queued long events such as saves. Keep the game windows visible." | tee -a "$dir/stall.txt" >&2
		fi
	done
	for p in "${PIDS[@]:-}"; do
		[[ -n "$p" ]] && kill -0 "$p" 2>/dev/null && command -v sample > /dev/null && sample "$p" 3 -file "$dir/stall-sample-$p.txt" > /dev/null 2>&1
	done
}
wait_for() { # file pattern seconds pid
	local file="$1" pattern="$2" limit="$3" pid="$4" t=0 stall="${QA_STALL_SECONDS:-240}"
	local size=-1 ssize idle=0 tick="" stick="" frozen=0
	while (( t < limit )); do
		[[ -f "$file" ]] && grep -q "$pattern" "$file" && return 0
		kill -0 "$pid" 2>/dev/null || return 2
		# RimWorld stops writing a log after 10 000 messages: results would never appear and the games
		# would keep running on their own (after the scenario the guest leaves and plays alone).
		grep -qs 'Reached max messages limit' "${LOG_DIR:-/nonexistent}"/*.log && return 3
		sleep 2; t=$((t + 2))
		if (( stall > 0 )) && [[ -f "$file" ]]; then
			ssize=$(stat -f %z "$file" 2>/dev/null || echo 0)
			if [[ "$ssize" == "$size" ]]; then idle=$((idle + 2)); else idle=0; size="$ssize"; fi
			if (( idle >= stall )); then stall_report "log $(basename "$file") silent for ${idle}s while the game process is alive (waiting for: $pattern)" "$file" "$pid"; return 4; fi
			if (( t % 10 == 0 )); then
				tick=$(last_tick "$file")
				# Tick 0 / empty means the game is still starting or loading; only a started clock can freeze.
				if [[ -n "$tick" && "$tick" != "0" && "$tick" == "$stick" ]]; then frozen=$((frozen + 10)); else frozen=0; stick="$tick"; fi
				if (( frozen >= stall )); then stall_report "lockstep tick frozen at $tick for ${frozen}s in $(basename "$file") (waiting for: $pattern)" "$file" "$pid"; return 4; fi
			fi
		fi
	done
	return 1
}

# QA_DLC=1: the test games also run Royalty, Ideology, Biotech, Anomaly and Odyssey (abilities, psycasts).
DLC_MODS=""
[[ -n "${QA_DLC:-}" ]] && DLC_MODS="$(dlc_mods_lines)"

# QA_MODS: <li> lines before the game (Harmony) and after RimCoop (everything else).
PRE_MODS=""; POST_MODS=""
qa_mods_lines() {
	local id nl=$'\n'
	for id in ${QA_MODS:-}; do
		if [[ "$id" == "brrainz.harmony" ]]; then PRE_MODS+="    <li>$id</li>$nl"; else POST_MODS+="    <li>$id</li>$nl"; fi
	done
}

# RimCoop Connector, a mod of its own: in the mod list right after RimCoop when the run has third-party mods
# (QA_CONNECTOR=1 or 0 decides it otherwise).
qa_connector_wanted() { [[ "${QA_CONNECTOR:-$([[ -n "${QA_MODS:-}" && "${QA_MODS}" != "brrainz.harmony" ]] && echo 1 || echo 0)}" == 1 ]]; }
qa_connector_install() { # gamedir
	local target="$1/Mods/RimCoopConnector"
	rm -rf "$target"
	qa_connector_wanted || return 0
	local qa="$ROOT/../RimCoopConnector/src/RimCoop.Connector.Support/bin/QA/net9.0" checker="$ROOT/../RimCoopConnector/src/RimCoop.Connector/bin/QA/net9.0"
	mkdir -p "$target/Assemblies" || return 1
	cp -R "$ROOT/../RimCoopConnector/Mod/About" "$ROOT/../RimCoopConnector/Mod/Languages" "$ROOT/../RimCoopConnector/Mod/Compat" "$target/" || return 1
	cp "$checker/RimCoop.Connector.dll" "$qa/RimCoop.Connector.Support.dll" "$qa/Multiplayer.dll" "$ROOT/lib/0MultiplayerAPI.dll" "$target/Assemblies/"
}

# Clones every QA_MODS folder into the test game's Mods folder (found by the packageId in About.xml).
qa_mods_install() { # app
	[[ -n "${QA_MODS:-}" ]] || return 0
	local workshop="$HOME/Library/Application Support/Steam/steamapps/workshop/content/294100"
	python3 -I "$ROOT/tests/Integration/install_mods.py" "$1/Mods" "$workshop" "$RIMWORLD_APP/Mods" $QA_MODS
}

profile() { # dir
	mkdir -p "$1/Config"
	cat > "$1/Config/ModsConfig.xml" <<EOF
<?xml version="1.0" encoding="utf-8"?>
<ModsConfigData>
  <version>$GAME_VERSION</version>
  <activeMods>
$PRE_MODS    <li>ludeon.rimworld</li>
$DLC_MODS    <li>stickeers.rimcoop</li>
$(qa_connector_wanted && echo "    <li>stickeers.rimcoop.connector</li>")
$POST_MODS  </activeMods>
  <knownExpansions>
    <li>ludeon.rimworld.royalty</li>
    <li>ludeon.rimworld.ideology</li>
    <li>ludeon.rimworld.biotech</li>
    <li>ludeon.rimworld.anomaly</li>
    <li>ludeon.rimworld.odyssey</li>
  </knownExpansions>
</ModsConfigData>
EOF
	# Every test game runs in Russian with the adaptive tutor (learning helper) off.
	cat > "$1/Config/Prefs.xml" <<EOF
<?xml version="1.0" encoding="utf-8"?>
<PrefsData>
  <langFolderName>Russian (Русский)</langFolderName>
  <adaptiveTrainingEnabled>False</adaptiveTrainingEnabled>
</PrefsData>
EOF
}

score_gravship() {
	local host="$1" guest="$2" log check
	local checks="fixture guest-denied launch-rejections ritual-a arrival-a move-rejections landed-a pilot-b ritual-b arrival-b both-landed rearm contention abort done"
	for log in "$host" "$guest"; do
		if grep -Eq 'QA GRAVSHIP\] FAIL|DESYNC at tick|Gravship transition failed|Patch class .* could not be applied' "$log"; then
			grep -E 'QA GRAVSHIP\] FAIL|DESYNC at tick|Gravship transition failed|Patch class .* could not be applied' "$log"
			return 1
		fi
		grep -q 'QA GRAVSHIP\] DONE' "$log" || return 1
		for check in $checks; do
			[[ $(grep -c "QA GRAVSHIP\] STATE $check " "$log") == 1 ]] || { echo "Missing or duplicate $check in $log"; return 1; }
		done
	done
	diff -u <(grep -o 'QA GRAVSHIP\] STATE .*' "$host") <(grep -o 'QA GRAVSHIP\] STATE .*' "$guest")
}

main() {
	local soak="" mode=""
	if [[ "${1:-}" == "--ui" ]]; then mode="ui"; shift; fi
	if [[ "${1:-}" == "--looks" ]]; then mode="looks"; shift; fi
	if [[ "${1:-}" == "--setup" ]]; then mode="setup"; shift; fi
	if [[ "${1:-}" == "--chareditor-edit" ]]; then mode="chareditoredit"; shift; export QA_MODS="${QA_MODS:-brrainz.harmony void.charactereditor}"; fi
	if [[ "${1:-}" == "--takeover" ]]; then mode="takeover"; shift; fi
	if [[ "${1:-}" == "--chareditor" ]]; then mode="chareditor"; shift; export QA_MODS="${QA_MODS:-brrainz.harmony void.charactereditor}"; fi
	if [[ "${1:-}" == "--manual" || "${1:-}" == "--gravship" ]]; then
		mode="${1#--}"; QA_DLC=1; shift
		DLC_MODS="$(dlc_mods_lines)"
	fi
	local features=""
	if [[ "${1:-}" == "--simulation" ]]; then
		SIMULATION_ONLY=1
		features="-rimcoopqasimulation"
		EXPECTED_CHECKS="paused-order resume-after-pause grouped-designation grouped-build session-alive guest-reconnect guest-pause-notice stop-resumes-clock"
		EXPECTED_HOST_CHECKS="host-autosave join-pause-notice"
		shift
	fi
	if [[ "${1:-}" == "--features" ]]; then
		features="$features -rimcoopqafeatures"; QA_DLC=1
		DLC_MODS="$(dlc_mods_lines)"
		# QA_ONLY=f-trade (comma-separated): only these feature tests.
		if [[ -n "${QA_ONLY:-}" ]]; then features="$features -rimcoopqaonly=$QA_ONLY"; EXPECTED_CHECKS="$EXPECTED_CHECKS ${QA_ONLY//,/ }"
		else EXPECTED_CHECKS="$EXPECTED_CHECKS $FEATURE_CHECKS"; fi
		# QA_IDLE_TICKS=N: after the tour the colony runs N ticks at Superfast without commands (a mini test of what the
		# tour leaves behind: with QA_ONLY=f-gear-eat this is the repro of the tick-21300 desync).
		if [[ "${QA_IDLE_TICKS:-0}" =~ ^[0-9]+$ && "${QA_IDLE_TICKS:-0}" -gt 0 ]]; then features="$features -rimcoopqaidle=$QA_IDLE_TICKS"; EXPECTED_CHECKS="$EXPECTED_CHECKS idle"; fi
		[[ -n "${QA_TIMEOUT_SET:-}" ]] || QA_TIMEOUT=$(( 1800 + ${QA_IDLE_TICKS:-0} / 20 ))
		shift
	fi
	if [[ "${1:-}" == "--scenarios" ]]; then
		features="$features -rimcoopqascenarios"; QA_DLC=1
		DLC_MODS="$(dlc_mods_lines)"
		if [[ -n "${QA_SCENARIOS:-}" ]]; then features="$features -rimcoopqascenarioonly=$QA_SCENARIOS"; EXPECTED_CHECKS="$EXPECTED_CHECKS ${QA_SCENARIOS//,/ }"
		else EXPECTED_CHECKS="$EXPECTED_CHECKS $SCENARIO_CHECKS"; fi
		[[ -n "${QA_TIMEOUT_SET:-}" ]] || QA_TIMEOUT=7200
		shift
	fi
	if [[ "${QA_FOCUSED:-0}" == 1 ]]; then
		local selected="${QA_SCENARIOS:-}"
		if [[ "$features" != *-rimcoopqascenarios* || ! "$selected" =~ ^s-[a-z0-9-]+$ ]]; then
			echo "RESULT: FAIL (QA_FOCUSED needs --scenarios and exactly one QA_SCENARIOS name)"
			exit 1
		fi
		SIMULATION_ONLY=1
		EXPECTED_CHECKS="$selected"
		EXPECTED_HOST_CHECKS=""
		features="$features -rimcoopqafocused"
	fi
	if [[ "${1:-}" == "--monkey" ]]; then
		# The guest presses every button, gizmo and menu entry of the UI states (qa/QaUiMonkey.cs).
		# QA_MONKEY=tab-Work,world runs just those states.
		features="$features -rimcoopqamonkey"; QA_DLC=1
		DLC_MODS="$(dlc_mods_lines)"
		[[ -n "${QA_MONKEY:-}" ]] && features="$features -rimcoopqamonkeyonly=$QA_MONKEY"
		EXPECTED_CHECKS="$EXPECTED_CHECKS ui-monkey"
		[[ -n "${QA_TIMEOUT_SET:-}" ]] || QA_TIMEOUT=7200
		shift
	fi
	if [[ "${1:-}" == "--soak" ]]; then
		soak="${2:-12000}"; [[ "$soak" =~ ^[0-9]+$ ]] || soak=12000
		EXPECTED_CHECKS="$EXPECTED_CHECKS soak"
		# Allow for the command suite and sustained simulation at substantially below the nominal tick rate.
		[[ -n "${QA_TIMEOUT_SET:-}" ]] || QA_TIMEOUT=$(( 2400 + 10#$soak / 60 ))
		shift; [[ "${1:-}" =~ ^[0-9]+$ ]] && shift
	fi
	# Cheap diagnostics always; the expensive traces only with QA_TRACE=full.
	local trace="-rimcoopdigestparts -rimcooprandsites"
	# QA_TRACE=rand: only the per-tick Rand call sites (a small trace for a mini test; "full" also logs every job, path, plant and mood line and reaches the game's 10 000-message log limit within minutes).
	[[ "${QA_TRACE:-}" == "rand" ]] && trace="$trace -rimcooprandsitesfull"
	[[ "${QA_TRACE:-}" == "full" ]] && trace="$trace -rimcooppathtrace -rimcoopjobtrace -rimcoopplanttrace -rimcoopmoodtrace -rimcooprandsitesfull"
	[[ "${QA_TRACE:-}" == "off" || ( -n "$soak" && -z "${QA_TRACE:-}" ) ]] && trace=""
	[[ -n "$soak" ]] && trace="$trace -rimcoopqalongrun"
	# QA_UIWRITES=1: list every game method that changed saved state outside the shared simulation.
	[[ -n "${QA_UIWRITES:-}" ]] && trace="$trace -rimcoopuiwrites"
	case "${1:-}" in
		--selftest) selftest; exit $? ;;
		--score) score "$2/host.log" "$2/guest.log"; v=$?; perf_summary "$2/host.log" "$2/guest.log"; rand_report "$2/host.log" "$2/guest.log"; exit $v ;;
	esac
	reserve_game_instances || exit 1
	if command -v caffeinate > /dev/null; then caffeinate -dis -w $$ & QA_AWAKE_PID=$!; disown "$QA_AWAKE_PID" 2>/dev/null; fi
	selftest > /dev/null || { echo "RESULT: FAIL (scorer selftest)"; exit 1; }
	mkdir -p "$QA_GAMES" "$QA_RESULTS" || exit 1
	if [[ ! -d "$GAME_17" ]]; then
		cp -cR "$STEAM_GAME" "$GAME_17" 2>/dev/null || cp -R "$STEAM_GAME" "$GAME_17"
		rm -rf "$GAME_17/Mods"; mkdir -p "$GAME_17/Mods"
	fi
	[[ -d "$RIMWORLD_APP" ]] || { echo "RESULT: FAIL (RimWorld not found at $RIMWORLD_APP)"; exit 1; }
	if [[ "${1:-}" != "--no-build" ]]; then
		dotnet build "$ROOT/../RimCoopConnector/src/RimCoop.Connector/RimCoop.Connector.csproj" -c QA -p:Qa=true "-p:RimWorldManaged=$RIMWORLD_APP/Contents/MacOS" -v q --nologo > "$QA_RESULTS/build.log" 2>&1 \
			|| { echo "RESULT: FAIL (QA build failed, see $QA_RESULTS/build.log)"; exit 1; }
	fi
	local qa="$ROOT/src/RimCoop.Mod/bin/QA/net9.0"
	[[ -f "$qa/RimCoop.dll" ]] || { echo "RESULT: FAIL (no QA build in $qa)"; exit 1; }

	local app="$RIMWORLD_APP" gamedir="$GAME_17"
	local mod="$gamedir/Mods/RimCoop"
	rm -rf "$mod"; mkdir -p "$mod"
	cp -R "$ROOT/Mod/About" "$mod/"; for extra in Languages Defs Textures Backgrounds Cheats; do [[ -d "$ROOT/Mod/$extra" ]] && cp -R "$ROOT/Mod/$extra" "$mod/"; done; mkdir -p "$mod/Assemblies"
	cp "$qa/RimCoop.dll" "$qa/RimCoop.Core.dll" "$mod/Assemblies/"
	qa_connector_install "$gamedir" || { echo "RESULT: FAIL (RimCoop Connector could not be installed)"; exit 1; }
	qa_mods_lines
	rm -rf "$gamedir/Mods/Harmony"; cp -R "$HOME/Library/Application Support/Steam/steamapps/workshop/content/294100/2009463077" "$gamedir/Mods/Harmony" || { echo "RESULT: FAIL (Harmony mod 2009463077 not found)"; exit 1; }
	PRE_MODS="    <li>brrainz.harmony</li>"$'\n'"$PRE_MODS"
	qa_mods_install "$gamedir" || { echo "RESULT: FAIL (QA_MODS could not be installed)"; exit 1; }
	GAME_VERSION="$(head -1 "$gamedir/Version.txt")"
	local run
	mkdir -p "$QA_RESULTS/runs" || exit 1
	run=$(mktemp -d "$QA_RESULTS/runs/$(date +%Y%m%d-%H%M%S).XXXXXX") || exit 1
	LOG_DIR="$run"; CURRENT_RUN="$run"
	local profiles="$run/profiles"
	# Everything this script prints from here on is also kept with the run.
	exec > >(tee -a "$run/result.txt") 2>&1
	[[ "${1:-}" == "--no-build" ]] || cp "$QA_RESULTS/build.log" "$run/build.log"
	if [[ -n "${QA_SAVE:-}" ]] && ! cp "$QA_SAVE" "$run/fixture.rws"; then
		echo "RESULT: FAIL (could not copy the QA save fixture)"
		exit 1
	fi
	profile "$profiles/host"; profile "$profiles/guest"
	# The Waylith engine has no -logFile: it logs to the console. This wrapper sends it to the file -logFile names.
	local bin="$run/run17.sh" real="$app/Contents/MacOS/RimWorld"
		cat > "$bin" <<WRAP
#!/bin/bash
log=""; args=()
while [[ \$# -gt 0 ]]; do if [[ "\$1" == "-logFile" ]]; then log="\$2"; shift 2; else args+=("\$1"); shift; fi; done
cd "$app/Contents/MacOS"
exec "$real" "\${args[@]}" > "\${log:-/dev/null}" 2>&1
WRAP
	chmod +x "$bin"
	[[ -x "$real" ]] || { echo "RESULT: FAIL (game executable not found)"; exit 1; }
	local window=(-screen-fullscreen 0 -screen-width "${QA_WIDTH:-1024}" -screen-height "${QA_HEIGHT:-720}")

	# --ui: one game in Russian, open every RimCoop window in the main menu and save screenshots
	# (tour-ru-*.png) into the run folder.
	if [[ "$mode" == "ui" ]]; then
		local lang dir pid w
		for lang in ru; do
			dir="$profiles/ui-$lang"; rm -rf "$dir"; profile "$dir"
			check_game_slot 0 || exit 1
			"$bin" "${window[@]}" -savedatafolder="$dir" -logFile "$run/ui-$lang.log" -rimcoopuitour -rimcoopqashot="$run/ui.png" ${QA_HOST_ARGS:-} > /dev/null 2>&1 &
			pid=$!; PIDS+=("$pid"); disown "$pid"
			wait_for "$run/ui-$lang.log" '\[RimCoop QA UITOUR DONE\]' 240 "$pid"
			w=$?
			kill "$pid" 2>/dev/null; sleep 2
			(( w == 0 )) || { echo "RESULT: FAIL (UI tour in $lang did not finish, see $run/ui-$lang.log)"; exit 1; }
		done
		echo "RESULT: PASS (UI tour)"
		ls "$run"/*.png 2>/dev/null | sed 's|.*/|  |'
		echo "Logs: $run"
		exit 0
	fi

	# --looks: a co-op game of two; the guest, whose window is on top, saves pictures of the minimap, the console
	# and the map preview (tests/Integration/UI/LookShots.cs) into the run folder.
	if [[ "$mode" == "looks" ]]; then
		check_game_slot 0 || exit 1
		"$bin" "${window[@]}" -savedatafolder="$profiles/host" -logFile "$run/host.log" -quicktest -rimcoopautohost > /dev/null 2>&1 &
		local lh=$!; PIDS+=("$lh"); disown "$lh"
		wait_for "$run/host.log" 'autohost listening' 300 "$lh" || { echo "RESULT: FAIL (host did not start hosting, see $run/host.log)"; exit 1; }
		check_game_slot 1 || exit 1
		"$bin" "${window[@]}" -savedatafolder="$profiles/guest" -logFile "$run/guest.log" -rimcoopautoclient=127.0.0.1:$PORT:$CODE "-rimcoopqalooks=$run/looks" > /dev/null 2>&1 &
		local lg=$!; PIDS+=("$lg"); disown "$lg"
		wait_for "$run/guest.log" '\[RimCoop QA LOOKS DONE\]' 600 "$lg"; local lw=$?
		cleanup
		ls "$run"/looks/*.png 2>/dev/null | sed 's|.*/|  |'
		echo "Logs: $run"
		(( lw == 0 )) || { echo "RESULT: FAIL (the pictures were not taken)"; exit 1; }
		(( $(ls "$run"/looks/*.png 2>/dev/null | wc -l) == 11 )) || { echo "RESULT: FAIL (pictures missing: the guest's window was hidden or minimised)"; exit 1; }
		echo "RESULT: PASS (looks)"; exit 0
	fi

	if [[ "$mode" == "gravship" ]]; then
		check_game_slot 0 || exit 1
		"$bin" "${window[@]}" -savedatafolder="$profiles/host" -logFile "$run/host.log" 			-quicktest -rimcoopautohost -rimcoopqagravship ${QA_HOST_ARGS:-} > /dev/null 2>&1 &
		local gh=$!; PIDS+=("$gh"); disown "$gh"
		wait_for "$run/host.log" 'autohost listening' 300 "$gh" || { echo "RESULT: FAIL (host startup, logs in $run)"; exit 1; }
		check_game_slot 1 || exit 1
		"$bin" "${window[@]}" -savedatafolder="$profiles/guest" -logFile "$run/guest.log" 			-rimcoopautoclient=127.0.0.1:$PORT:$CODE -rimcoopqagravship ${QA_GUEST_ARGS:-} > /dev/null 2>&1 &
		local gg=$!; PIDS+=("$gg"); disown "$gg"
		wait_for "$run/host.log" 'QA GRAVSHIP\] \(DONE\|FAIL\)' "$QA_TIMEOUT" "$gh" &&
			wait_for "$run/guest.log" 'QA GRAVSHIP\] \(DONE\|FAIL\)' 10 "$gg"
		grep -h 'QA GRAVSHIP] STATE' "$run/host.log"
		echo "Logs: $run"
		if score_gravship "$run/host.log" "$run/guest.log"; then echo "RESULT: PASS (paired gravship)"; exit 0; fi
		[[ -f "$run/stall.txt" ]] && echo "Stalled: $(head -1 "$run/stall.txt" | sed 's/^STALL: //')"
		echo "RESULT: FAIL (paired gravship)"; exit 1
	fi

	# --chareditor: Character Editor on the starting pawns page: the guest looks around, the host's edit reaches it.
	if [[ "$mode" == "chareditor" ]]; then
		check_game_slot 0 || exit 1
		"$bin" "${window[@]}" -savedatafolder="$profiles/host" -logFile "$run/host.log" -rimcoopqasetuphost -rimcoopqacehost > /dev/null 2>&1 &
		local ch=$!; PIDS+=("$ch"); disown "$ch"
		wait_for "$run/host.log" 'autohost listening' 300 "$ch" || { echo "RESULT: FAIL (host did not open the lobby, see $run/host.log)"; exit 1; }
		check_game_slot 1 || exit 1
		"$bin" "${window[@]}" -savedatafolder="$profiles/guest" -logFile "$run/guest.log" -rimcoopautoclient=127.0.0.1:$PORT:$CODE -rimcoopqasetupguest -rimcoopqaceguest -rimcoopqashot="$run/ce.png" > /dev/null 2>&1 &
		local cg=$!; PIDS+=("$cg"); disown "$cg"
		wait_for "$run/guest.log" '\[RimCoop QA CE\] [PF]A[SI]' 900 "$cg"
		cleanup; sleep 2
		grep -a -h -o '\[RimCoop QA CE\].*' "$run/host.log" "$run/guest.log"
		echo "Logs: $run"
		if grep -aq '\[RimCoop QA CE\] PASS' "$run/guest.log" && grep -aq 'pawns unchanged=True' "$run/guest.log" && ! grep -aq 'ran=False\|opened=False' "$run/guest.log"; then echo "RESULT: PASS (Character Editor)"; exit 0; fi
		echo "RESULT: FAIL"; exit 1
	fi

	# --chareditor-edit: in a running game the guest edits and applies; both must have the edit and stay in step.
	if [[ "$mode" == "chareditoredit" ]]; then
		check_game_slot 0 || exit 1
		"$bin" "${window[@]}" -savedatafolder="$profiles/host" -logFile "$run/host.log" -quicktest -rimcoopautohost -rimcoopqaceedithost ${QA_CE_ARGS:-} > /dev/null 2>&1 &
		local eh=$!; PIDS+=("$eh"); disown "$eh"
		wait_for "$run/host.log" 'autohost listening' 300 "$eh" || { echo "RESULT: FAIL (host did not start hosting, see $run/host.log)"; exit 1; }
		check_game_slot 1 || exit 1
		"$bin" "${window[@]}" -savedatafolder="$profiles/guest" -logFile "$run/guest.log" -rimcoopautoclient=127.0.0.1:$PORT:$CODE -rimcoopqaceeditguest ${QA_CE_ARGS:-} > /dev/null 2>&1 &
		local eg=$!; PIDS+=("$eg"); disown "$eg"
		wait_for "$run/guest.log" '\[RimCoop QA CE\] [PF]A[SI]' 600 "$eg"
		wait_for "$run/host.log" '\[RimCoop QA CE\] [PF]A[SI]' 90 "$eh"
		cleanup; sleep 2
		grep -a -h -o '\[RimCoop QA CE\].*' "$run/host.log" "$run/guest.log"
		grep -a -h -o 'DESYNC at tick.*\|Lockstep fault.*' "$run/host.log" "$run/guest.log" | head -5
		echo "Logs: $run"
		if grep -aq 'QA CE\] PASS host' "$run/host.log" && grep -aq 'QA CE\] PASS guest' "$run/guest.log" && ! grep -aq 'DESYNC at tick\|Lockstep fault' "$run/host.log" "$run/guest.log"; then echo "RESULT: PASS (guest edit)"; exit 0; fi
		echo "RESULT: FAIL"; exit 1
	fi

	# --takeover: the host process is killed mid-game; the guest must continue its saved copy as the new host.
	if [[ "$mode" == "takeover" ]]; then
		check_game_slot 0 || exit 1
		"$bin" "${window[@]}" -savedatafolder="$profiles/host" -logFile "$run/host.log" -quicktest -rimcoopautohost > /dev/null 2>&1 &
		local th=$!; PIDS+=("$th"); disown "$th"
		wait_for "$run/host.log" 'autohost listening' 300 "$th" || { echo "RESULT: FAIL (host did not start hosting, see $run/host.log)"; exit 1; }
		check_game_slot 1 || exit 1
		"$bin" "${window[@]}" -savedatafolder="$profiles/guest" -logFile "$run/guest.log" -rimcoopautoclient=127.0.0.1:$PORT:$CODE -rimcoopqatakeover -rimcoopqashot="$run/takeover.png" > /dev/null 2>&1 &
		local tg=$!; PIDS+=("$tg"); disown "$tg"
		wait_for "$run/guest.log" 'QA LOCKSTEP CLIENT\] tick=[1-9]' 300 "$tg" || { echo "RESULT: FAIL (guest did not join the colony, see $run/guest.log)"; exit 1; }
		kill -9 "$th" 2>/dev/null
		wait_for "$run/guest.log" '\[RimCoop QA TAKEOVER\] [PF]A[SI]' 300 "$tg" || { echo "RESULT: FAIL (no takeover verdict, see $run/guest.log)"; exit 1; }
		grep -a -o '\[RimCoop QA TAKEOVER\].*' "$run/guest.log"
		if grep -aq '\[RimCoop QA TAKEOVER\] PASS' "$run/guest.log"; then echo "RESULT: PASS"; else echo "RESULT: FAIL (takeover, see $run/guest.log)"; fi
		echo "Logs: $run"
		exit 0
	fi

	# --manual: two games for testing by hand. They are not stopped when this script ends.
	if [[ "$mode" == "manual" ]]; then
		local mh mg
		local big=(-screen-fullscreen 0 -screen-width 1280 -screen-height 800)
		check_game_slot 0 || exit 1
		"$bin" "${big[@]}" -savedatafolder="$profiles/host" -logFile "$run/host.log" -rimcoopqalobbyhost > /dev/null 2>&1 &
		mh=$!; disown "$mh"
		wait_for "$run/host.log" 'manual lobby listening' 300 "$mh" || { echo "RESULT: FAIL (host did not open the lobby, see $run/host.log)"; kill "$mh" 2>/dev/null; exit 1; }
		check_game_slot 1 || exit 1
		"$bin" "${big[@]}" -savedatafolder="$profiles/guest" -logFile "$run/guest.log" -rimcoopautoclient=127.0.0.1:$PORT:$CODE > /dev/null 2>&1 &
		mg=$!; disown "$mg"
		wait_for "$run/guest.log" 'connected=True' 300 "$mg" || { echo "RESULT: FAIL (guest did not connect, see $run/guest.log)"; exit 1; }
		echo "MANUAL: host pid $mh, guest pid $mg (stop them with: kill $mh $mg)"
		echo "Logs: $run"
		exit 0
	fi

	# --setup: the host opens a lobby and walks through the new-colony pages; the guest must show each one
	# as the game's own window (SetupMirror) and end with the host's pawns. Screenshots: setup-*.png.
	if [[ "$mode" == "setup" ]]; then
		local startflag=""; [[ -n "${QA_SETUP_START:-}" ]] && startflag="-rimcoopqasetupstart"; [[ -n "${QA_SETUP_PREVIEW:-}" ]] && startflag="$startflag -rimcoopqapreview"; [[ -n "${QA_SETUP_HOLDSITE:-}" ]] && startflag="$startflag -rimcoopqaholdsite"
		check_game_slot 0 || exit 1
		"$bin" "${window[@]}" -savedatafolder="$profiles/host" -logFile "$run/host.log" -rimcoopqasetuphost $startflag ${QA_HOST_ARGS:-} > /dev/null 2>&1 &
		local sh=$!; PIDS+=("$sh"); disown "$sh"
		wait_for "$run/host.log" 'autohost listening' 300 "$sh" || { echo "RESULT: FAIL (host did not open the lobby, see $run/host.log)"; exit 1; }
		check_game_slot 1 || exit 1
		"$bin" "${window[@]}" -savedatafolder="$profiles/guest" -logFile "$run/guest.log" -rimcoopautoclient=127.0.0.1:$PORT:$CODE -rimcoopqasetupguest $startflag -rimcoopqashot="$run/setup.png" > /dev/null 2>&1 &
		local sg=$!; PIDS+=("$sg"); disown "$sg"
		wait_for "$run/guest.log" '\[RimCoop QA SETUP DONE\]' 900 "$sg"
		local w=$?
		# QA_SETUP_START=1: the host also starts the colony; how long until the guest is in the shared game.
		if [[ -n "${QA_SETUP_START:-}" && $w -eq 0 ]]; then
			wait_for "$run/guest.log" '\[RimCoop QA SETUP STARTED\]' 600 "$sg"; local ws=$?
			grep -o '\[RimCoop QA SETUP STARTED\].*' "$run/guest.log" | tail -1
			(( ws == 0 )) || { echo "RESULT: FAIL (the guest did not get the new colony within 10 minutes, logs in $run)"; grep -o 'SETUP WAIT\].*' "$run/guest.log" | tail -3; exit 1; }
		fi
		cleanup; sleep 2
		(( w == 0 )) || { echo "RESULT: FAIL (setup walk did not finish, logs in $run)"; exit 1; }
		local done hostpawns guestpawns
		done=$(grep -o '\[RimCoop QA SETUP DONE\].*' "$run/guest.log" | tail -1)
		hostpawns=$(grep -o 'SETUP HOST\] page=RimWorld.Page_ConfigureStartingPawns pawns=.*' "$run/host.log" | tail -1 | sed 's/.*pawns=//')
		guestpawns=$(echo "$done" | sed 's/.*lastPawns=//')
		echo "$done"
		grep -h "copy of the host's\|planet generated here differs\|Could not read the host" "$run/guest.log" | sort -u | head -20
		echo "Host pawns:  $hostpawns"; echo "Guest pawns: $guestpawns"
		ls "$run"/setup-*.png 2>/dev/null | sed 's|.*/|  |'
		echo "Logs: $run"
		if [[ "$done" == *"=0"* || -z "$hostpawns" || "$hostpawns" != "$guestpawns" ]]; then echo "RESULT: FAIL"; exit 1; fi
		echo "RESULT: PASS (setup copy)"; exit 0
	fi

	local start="-quicktest" autosave="-rimcoopqaautosave" host_scenario=""
	if [[ "${QA_FOCUSED:-0}" == 1 ]]; then
		autosave=""
		host_scenario="-rimcoopqascenarioonly=$QA_SCENARIOS"
	fi
	if [[ -n "${QA_SAVE:-}" ]]; then
		mkdir -p "$profiles/host/Saves"
		cp "$run/fixture.rws" "$profiles/host/Saves/RimCoopQaFixture.rws" || exit 1
		start="-rimcoopqafixture"
	fi
	local fault_pattern="" fault_args=""
	case "${QA_EXPECT_LOCKSTEP_FAULT:-}" in
		"") ;;
		gap) fault_args='-rimcoopdropstep' ;;
		repair) fault_args="-rimcoopinject=${QA_INJECT:-research}" ;;
		digest) fault_args='-rimcoopforcedesync' ;;
		checkpoint) fault_pattern='Checkpoint checksum mismatch'; fault_args='-rimcoopforcecheckpointmismatch' ;;
		*) echo "RESULT: FAIL (invalid QA_EXPECT_LOCKSTEP_FAULT)"; exit 1 ;;
	esac
	check_game_slot 0 || exit 1
	"$bin" "${window[@]}" -savedatafolder="$profiles/host" -logFile "$run/host.log" \
		"$start" -rimcoopautohost -rimcoopcmdtrace $trace $autosave $host_scenario ${QA_HOST_ARGS:-} > /dev/null 2>&1 &
	local host_pid=$!; PIDS+=("$host_pid"); disown "$host_pid"
	wait_for "$run/host.log" 'autohost listening' 300 "$host_pid"
	case $? in 1) echo "RESULT: TIMEOUT (host did not start hosting)"; exit 1 ;; 2) echo "RESULT: FAIL (host process exited, see $run/host.log)"; exit 1 ;; esac

	local guest_port="$PORT"
	if [[ -n "${QA_RTT_MS:-}${QA_JITTER_MS:-}" ]]; then
		python3 "$ROOT/tests/Integration/latency_proxy.py" "$PORT" "${QA_RTT_MS:-0}" "${QA_JITTER_MS:-0}" > "$run/proxy.log" 2>&1 &
		local proxy_pid=$!; PIDS+=("$proxy_pid")
		if ! wait_for "$run/proxy.log" '^PORT=[0-9]' 10 "$proxy_pid"; then
			echo "RESULT: FAIL (latency proxy did not start, see $run/proxy.log)"; exit 1
		fi
		guest_port=$(sed -n 's/^PORT=//p' "$run/proxy.log" | head -1)
	fi
	check_game_slot 1 || exit 1
	${QA_GUEST_ARCH:+arch -$QA_GUEST_ARCH} "$bin" "${window[@]}" -savedatafolder="$profiles/guest" -logFile "$run/guest.log" \
		-rimcoopautoclient=127.0.0.1:$guest_port:$CODE -rimcoopautocommands -rimcoopcmdtrace -rimcoopqastopcheck $features $trace ${soak:+-rimcoopqasoak=$soak} $fault_args ${QA_GUEST_ARGS:-} > /dev/null 2>&1 &
	local guest_pid=$!; PIDS+=("$guest_pid"); disown "$guest_pid"
	# A dropped step is not fatal: the host reloads everyone and the guest plays on.
	if [[ "${QA_EXPECT_LOCKSTEP_FAULT:-}" == gap ]]; then
		if ! wait_for "$run/guest.log" 'Lockstep fault at tick .*: Step gap' "$QA_TIMEOUT" "$guest_pid"; then
			echo "RESULT: FAIL (guest did not report the step gap, logs in $run)"; exit 1
		fi
		if ! wait_for "$run/host.log" 'Resync scheduled: Step gap' 120 "$host_pid"; then
			echo "RESULT: FAIL (host did not schedule a resync, logs in $run)"; exit 1
		fi
		local waited_ready=0
		until sed -n '/Lockstep fault at tick/,$p' "$run/guest.log" | grep -q 'Lockstep client ready at tick'; do
			if (( waited_ready >= 300 )) || ! kill -0 "$guest_pid" 2>/dev/null; then
				echo "RESULT: FAIL (guest did not resume after the step gap, logs in $run)"; exit 1
			fi
			sleep 2; waited_ready=$((waited_ready + 2))
		done
		echo "RESULT: PASS (guest resumed after a step gap)"
		echo "Logs: $run"
		cleanup; exit 0
	fi
	# A small difference is copied without a resync; a pawn in another cell still needs one.
	if [[ "${QA_EXPECT_LOCKSTEP_FAULT:-}" == repair ]]; then
		local want='Silent repair confirmed' avoid='Resync scheduled'
		if [[ "${QA_INJECT:-research}" == pawn ]]; then want='Resync scheduled: State mismatch'; avoid='Silent repair confirmed'; fi
		if ! wait_for "$run/host.log" "$want" "$QA_TIMEOUT" "$host_pid"; then
			echo "RESULT: FAIL (host did not report '$want', logs in $run)"; exit 1
		fi
		if ! grep -q 'injected a desync' "$run/guest.log" || grep -q "$avoid" "$run/host.log"; then
			echo "RESULT: FAIL (nothing injected or '$avoid' appeared, logs in $run)"; exit 1
		fi
		# A resync follows a pawn difference: wait for the guest's trace and the host's comparison (it names the first command with a different RNG use).
		if [[ "${QA_INJECT:-research}" == pawn ]]; then
			local plogs="$profiles/host/RimCoop/Logs" pwaited=0
			until grep -qs 'First command with different RNG use' "$plogs"/RimCoop*.log; do
				if (( pwaited >= 60 )) || ! kill -0 "$host_pid" 2>/dev/null; then
					echo "RESULT: FAIL (host did not compare the guest's trace after the pawn difference, logs in $run)"; exit 1
				fi
				sleep 2; pwaited=$((pwaited + 2))
			done
		fi
		echo "RESULT: PASS ($want after ${QA_INJECT:-research})"
		echo "Logs: $run"
		cleanup; exit 0
	fi
	# A forced digest difference is repaired by a resync, not by stopping: both peers write "Last desync", the host
	# compares the guest's trace and names the first command with a different RNG use.
	if [[ "${QA_EXPECT_LOCKSTEP_FAULT:-}" == digest ]]; then
		if ! wait_for "$run/host.log" 'Resync scheduled: State mismatch at tick' "$QA_TIMEOUT" "$host_pid"; then
			echo "RESULT: FAIL (host did not schedule a resync for the forced desync, logs in $run)"; exit 1
		fi
		if ! grep -q 'forced desync digest' "$run/guest.log"; then
			echo "RESULT: FAIL (nothing was forced, logs in $run)"; exit 1
		fi
		local logs="$profiles/host/RimCoop/Logs" waited_trace=0
		until grep -qs 'First command with different RNG use' "$logs"/RimCoop*.log; do
			if (( waited_trace >= 60 )) || ! kill -0 "$host_pid" 2>/dev/null; then
				echo "RESULT: FAIL (host did not compare the guest's trace: no 'First command with different RNG use', logs in $run)"; exit 1
			fi
			sleep 2; waited_trace=$((waited_trace + 2))
		done
		if [[ ! -s "$logs/Last desync host.txt" || ! -s "$logs/Last desync guest.txt" ]]; then
			echo "RESULT: FAIL (Last desync host/guest.txt missing, logs in $run)"; exit 1
		fi
		echo "RESULT: PASS (resync after a forced digest difference; $(grep -h -o 'First command with different RNG use: [^.]*' "$logs"/RimCoop*.log | head -1))"
		echo "Logs: $run"
		cleanup; exit 0
	fi
	if [[ -n "$fault_pattern" ]]; then
		local role log pid tick observed
		for role in host guest; do
			log="$run/$role.log"
			pid="$host_pid"; [[ "$role" == guest ]] && pid="$guest_pid"
			if ! wait_for "$log" "Lockstep fault at tick .*: $fault_pattern" "$QA_TIMEOUT" "$pid"; then
				echo "RESULT: FAIL ($role did not stop for $fault_pattern, logs in $run)"; exit 1
			fi
		done
		sleep 12
		for role in host guest; do
			log="$run/$role.log"
			pid="$host_pid"; [[ "$role" == guest ]] && pid="$guest_pid"
			tick=$(sed -nE 's/.*Lockstep fault at tick ([0-9]+):.*/\1/p' "$log" | head -1)
			observed=$(sed -n '/Lockstep fault at tick/,$p' "$log" | sed -nE 's/.*QA LOCKSTEP [A-Z]+\] tick=([0-9]+).*/\1/p' | tail -2)
			if ! kill -0 "$pid" 2>/dev/null || [[ -z "$tick" || "$observed" != "$(printf '%s\n%s' "$tick" "$tick")" ]] ||
			   sed -n '/Lockstep fault at tick/,$p' "$log" | grep -q 'Lockstep resumed at tick'; then
				echo "RESULT: FAIL ($role changed tick after fault or stopped reporting, logs in $run)"; exit 1
			fi
		done
		echo "RESULT: PASS (both clocks held after $fault_pattern)"
		echo "Logs: $run"
		cleanup; exit 0
	fi
	wait_for "$run/guest.log" '\[RimCoop QA DONE\]' "$QA_TIMEOUT" "$guest_pid"
	local waited=$?
	kill -0 "$host_pid" 2>/dev/null || { echo "RESULT: FAIL (host process exited during the run, see $run)"; exit 1; }
	cleanup; sleep 2
	if (( waited == 1 )); then echo "RESULT: TIMEOUT (guest scenario not finished in ${QA_TIMEOUT}s, logs in $run)"; exit 1; fi
	if (( waited == 2 )); then echo "RESULT: FAIL (guest process exited, logs in $run)"; exit 1; fi
	if (( waited == 3 )); then echo "RESULT: FAIL (a game stopped writing its log at RimWorld's 10 000-message limit, logs in $run)"; exit 1; fi
	if (( waited == 4 )); then echo "RESULT: FAIL (stalled: $(head -1 "$run/stall.txt" 2>/dev/null | sed 's/^STALL: //'); stack samples and last ticks in $run/stall*.txt)"; exit 1; fi
	score "$run/host.log" "$run/guest.log"
	local verdict=$?
	perf_summary "$run/host.log" "$run/guest.log"
	rand_report "$run/host.log" "$run/guest.log"
	uiwrite_report "$run"
	local holds; holds=$(grep -o 'Game no longer held after [0-9.]* s' "$run/host.log" | grep -o '[0-9.]* s' | paste -sd, - | sed 's/,/, /g')
	[[ -n "$holds" ]] && echo "Game held for joins and resyncs: $holds"
	echo "Logs: $run"
	exit $verdict
}

main "$@"
