/* Charlie Murder Vita rebuild: small native entry points the managed side calls by name. */
#include "cm_host.h"

/* The game asks for its SDL2 platform name to pick config/save folders; "Linux" makes it use
 * XDG_CONFIG_HOME / XDG_DATA_HOME, which the host points at CM_DATA_DIR. */
const char *CM_SDL2_GetPlatform(void)
{
	return "Linux";
}

/* L2/R2 from the front (0) or rear (1) touch panel: the game's settings menu option (TRIGGERS: FRONT/BACK TOUCH,
 * in place of vibration). As in the original port's SDL3 (read from its eboot): every finger on the chosen panel
 * presses a trigger fully, the left one if it is on the left half of the panel (x < 960 of 1920), else the right one.
 * Read by FNA's GetGamePadState (cm_touch_triggers: bit 0 left, bit 1 right). */
#include <psp2/touch.h>
static int g_trigger_touch_rear;
static int g_touch_started;

int cm_touch_triggers(void)
{
	if (!g_touch_started) {
		sceTouchSetSamplingState(SCE_TOUCH_PORT_FRONT, SCE_TOUCH_SAMPLING_STATE_START);
		sceTouchSetSamplingState(SCE_TOUCH_PORT_BACK, SCE_TOUCH_SAMPLING_STATE_START);
		g_touch_started = 1;
	}
	SceTouchData d;
	if (sceTouchPeek(g_trigger_touch_rear ? SCE_TOUCH_PORT_BACK : SCE_TOUCH_PORT_FRONT, &d, 1) <= 0)
		return 0;
	int bits = 0;
	for (unsigned i = 0; i < d.reportNum && i < 8; i++)
		bits |= d.report[i].x < 960 ? 1 : 2;
	return bits;
}

void SDL_CM_SetTriggerTouchPort(int back)
{
	if (back != g_trigger_touch_rear)
		cm_log("INPUT triggers from the %s touch panel", back ? "rear" : "front");
	g_trigger_touch_rear = back;
}
