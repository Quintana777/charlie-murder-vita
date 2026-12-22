/* Charlie Murder Vita rebuild: route FNA3D's SDL_GL_* calls to vitaGL directly.
   The vitasdk SDL3 only knows the PVR GLES path; vitaGL owns the display itself.
   Force-included (-include) into FNA3D's sources, before the SDL headers. */
#ifndef CM_VITA_GL_H
#define CM_VITA_GL_H
#ifdef __vita__
#define SDL_GL_SetAttribute     CMVGL_SetAttribute
#define SDL_GL_GetAttribute     CMVGL_GetAttribute
#define SDL_GL_LoadLibrary      CMVGL_LoadLibrary
#define SDL_GL_CreateContext    CMVGL_CreateContext
#define SDL_GL_DestroyContext   CMVGL_DestroyContext
#define SDL_GL_GetProcAddress   CMVGL_GetProcAddress
#define SDL_GL_SwapWindow       CMVGL_SwapWindow
#define SDL_GL_SetSwapInterval  CMVGL_SetSwapInterval
#define SDL_GL_GetSwapInterval  CMVGL_GetSwapInterval
#define SDL_GL_MakeCurrent      CMVGL_MakeCurrent
#define SDL_GetWindowSizeInPixels CMVGL_GetWindowSizeInPixels
#endif
#endif
