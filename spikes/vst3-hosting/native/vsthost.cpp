// Spike #188: a minimal VST3 instrument host with a C API (load, note, process, editor, unload), built on the VST 3 SDK's hosting
// classes (MIT since 3.8). Not thread-safe: vh_note and vh_process come from the audio thread, the rest from one UI thread.

#include "public.sdk/source/vst/hosting/eventlist.h"
#include "public.sdk/source/vst/hosting/hostclasses.h"
#include "public.sdk/source/vst/hosting/module.h"
#include "public.sdk/source/vst/hosting/parameterchanges.h"
#include "public.sdk/source/vst/hosting/plugprovider.h"
#include "public.sdk/source/vst/hosting/processdata.h"
#include "public.sdk/source/vst/utility/stringconvert.h"
#include "pluginterfaces/gui/iplugview.h"
#include "pluginterfaces/vst/ivstaudioprocessor.h"
#include "pluginterfaces/vst/ivsteditcontroller.h"
#include "pluginterfaces/vst/ivstprocesscontext.h"

#include <windows.h>
#include <gdiplus.h>
#include <cstring>
#include <memory>
#include <string>

using namespace Steinberg;
using namespace Steinberg::Vst;

namespace {

HostApplication gHostApp;

// Resizes the window the editor sits in when the plug-in asks.
class PlugFrame : public IPlugFrame
{
public:
	HWND window = nullptr;
	tresult PLUGIN_API resizeView (IPlugView* view, ViewRect* r) override
	{
		if (window)
			SetWindowPos (window, nullptr, 0, 0, r->getWidth (), r->getHeight (), SWP_NOMOVE | SWP_NOZORDER);
		return view->onSize (r);
	}
	tresult PLUGIN_API queryInterface (const TUID iid, void** obj) override
	{
		if (FUnknownPrivate::iidEqual (iid, IPlugFrame::iid) || FUnknownPrivate::iidEqual (iid, FUnknown::iid))
		{
			*obj = this;
			return kResultOk;
		}
		*obj = nullptr;
		return kNoInterface;
	}
	uint32 PLUGIN_API addRef () override { return 1; }
	uint32 PLUGIN_API release () override { return 1; }
};

struct Host
{
	VST3::Hosting::Module::Ptr module;
	IPtr<PlugProvider> provider;
	IPtr<IComponent> component;
	IPtr<IAudioProcessor> processor;
	IPtr<IEditController> controller;
	HostProcessData data;
	ProcessContext context {};
	EventList events;
	ParameterChanges parameters;
	int32 maxBlock = 0;
	std::string name;
	IPtr<IPlugView> view;
	PlugFrame frame;
};

void copy (const std::string& text, char* out, int length)
{
	if (out && length > 0)
	{
		strncpy_s (out, length, text.c_str (), _TRUNCATE);
	}
}

} // namespace

extern "C" {

// Loads the first audio module class of a .vst3 (an instrument), set up for stereo float processing; null on failure (error says why).
__declspec (dllexport) void* vh_load (const char* path, double sampleRate, int maxBlock, char* error, int errorLength)
{
	PluginContextFactory::instance ().setPluginContext (&gHostApp);
	std::string why;
	auto host = std::make_unique<Host> ();
	host->module = VST3::Hosting::Module::create (path, why);
	if (!host->module)
	{
		copy ("Module: " + why, error, errorLength);
		return nullptr;
	}
	auto factory = host->module->getFactory ();
	for (auto& info : factory.classInfos ())
		if (info.category () == kVstAudioEffectClass)
		{
			host->name = info.name ();
			host->provider = owned (new PlugProvider (factory, info, true));
			break;
		}
	if (!host->provider || !host->provider->initialize ())
	{
		copy ("No audio module class could be created", error, errorLength);
		return nullptr;
	}
	host->component = host->provider->getComponentPtr ();
	host->controller = host->provider->getControllerPtr ();
	host->processor = U::cast<IAudioProcessor> (host->component);
	if (!host->component || !host->processor)
	{
		copy ("No audio processor", error, errorLength);
		return nullptr;
	}

	// The main stereo output and the first event input; every other bus off.
	for (int32 dir = 0; dir < 2; dir++)
		for (int32 type = 0; type < 2; type++)
		{
			auto count = host->component->getBusCount (type, dir);
			for (int32 i = 0; i < count; i++)
				host->component->activateBus (type, dir, i, i == 0 && ((type == kAudio && dir == kOutput) || (type == kEvent && dir == kInput)));
		}
	SpeakerArrangement stereo = SpeakerArr::kStereo;
	host->processor->setBusArrangements (nullptr, 0, &stereo, 1);

	ProcessSetup setup {kRealtime, kSample32, maxBlock, sampleRate};
	if (host->processor->setupProcessing (setup) != kResultOk)
	{
		copy ("setupProcessing failed", error, errorLength);
		return nullptr;
	}
	host->maxBlock = maxBlock;
	host->data.prepare (*host->component, maxBlock, kSample32);
	host->data.inputEvents = &host->events;
	host->data.inputParameterChanges = &host->parameters;
	host->data.processContext = &host->context;
	host->context.sampleRate = sampleRate;
	host->context.tempo = 120;
	host->context.state = ProcessContext::kTempoValid;
	if (host->component->setActive (true) != kResultOk)
	{
		copy ("setActive failed", error, errorLength);
		return nullptr;
	}
	host->processor->setProcessing (true);
	return host.release ();
}

__declspec (dllexport) int vh_name (void* handle, char* name, int length)
{
	copy (static_cast<Host*> (handle)->name, name, length);
	return 1;
}

// The output buses as "name:channels:active;" (to see where an instrument puts its main mix).
__declspec (dllexport) int vh_buses (void* handle, char* text, int length)
{
	auto* host = static_cast<Host*> (handle);
	std::string all;
	for (int32 i = 0; i < host->component->getBusCount (kAudio, kOutput); i++)
	{
		BusInfo info {};
		host->component->getBusInfo (kAudio, kOutput, i, info);
		all += StringConvert::convert (info.name, 128) + ":" + std::to_string (info.channelCount) + ";";
	}
	copy (all, text, length);
	return host->component->getBusCount (kAudio, kOutput);
}

// A note on (velocity 1-127) or off (velocity 0) at a frame of the next block, on channel 10 (index 9).
__declspec (dllexport) void vh_note (void* handle, int frame, int key, int velocity)
{
	auto* host = static_cast<Host*> (handle);
	Event e {};
	e.busIndex = 0;
	e.sampleOffset = frame;
	if (velocity > 0)
	{
		e.type = Event::kNoteOnEvent;
		e.noteOn.channel = 9;
		e.noteOn.pitch = static_cast<int16> (key);
		e.noteOn.velocity = velocity / 127.f;
		e.noteOn.noteId = -1;
	}
	else
	{
		e.type = Event::kNoteOffEvent;
		e.noteOff.channel = 9;
		e.noteOff.pitch = static_cast<int16> (key);
		e.noteOff.noteId = -1;
	}
	host->events.addEvent (e);
}

// Renders a block into left and right (frames <= maxBlock); 1 on success.
__declspec (dllexport) int vh_process (void* handle, float* left, float* right, int frames)
{
	auto* host = static_cast<Host*> (handle);
	host->data.numSamples = frames;
	auto ok = host->processor->process (host->data) == kResultOk;
	host->context.projectTimeSamples += frames;
	host->context.continousTimeSamples += frames;
	host->events.clear ();
	host->parameters.clearQueue ();
	if (!ok || host->data.numOutputs < 1 || host->data.outputs[0].numChannels < 1)
		return 0;
	auto& bus = host->data.outputs[0];
	memcpy (left, bus.channelBuffers32[0], frames * sizeof (float));
	memcpy (right, bus.channelBuffers32[bus.numChannels > 1 ? 1 : 0], frames * sizeof (float));
	return 1;
}

// Opens the editor in a child window of parent (an HWND, e.g. Avalonia's NativeControlHost); returns its size.
__declspec (dllexport) int vh_editor_open (void* handle, void* parent, int* width, int* height)
{
	auto* host = static_cast<Host*> (handle);
	if (!host->controller)
		return 0;
	host->view = owned (host->controller->createView (ViewType::kEditor));
	if (!host->view || host->view->isPlatformTypeSupported (kPlatformTypeHWND) != kResultTrue)
		return 0;
	host->frame.window = static_cast<HWND> (parent);
	host->view->setFrame (&host->frame);
	if (host->view->attached (parent, kPlatformTypeHWND) != kResultOk)
		return 0;
	ViewRect rect {};
	host->view->getSize (&rect);
	*width = rect.getWidth ();
	*height = rect.getHeight ();
	return 1;
}

__declspec (dllexport) void vh_editor_close (void* handle)
{
	auto* host = static_cast<Host*> (handle);
	if (host->view)
	{
		host->view->removed ();
		host->view->setFrame (nullptr);
		host->view = nullptr;
	}
}

// Saves a window's content as PNG (to check the editor drew).
__declspec (dllexport) int vh_capture (void* window, const wchar_t* path)
{
	using namespace Gdiplus;
	GdiplusStartupInput input;
	ULONG_PTR token;
	GdiplusStartup (&token, &input, nullptr);
	RECT r;
	GetWindowRect (static_cast<HWND> (window), &r);
	auto w = r.right - r.left, h = r.bottom - r.top;
	auto screen = GetDC (nullptr);
	auto dc = CreateCompatibleDC (screen);
	auto bitmap = CreateCompatibleBitmap (screen, w, h);
	auto old = SelectObject (dc, bitmap);
	PrintWindow (static_cast<HWND> (window), dc, PW_RENDERFULLCONTENT);
	SelectObject (dc, old);
	int ok = 0;
	{
		Bitmap image (bitmap, nullptr);
		CLSID png;
		CLSIDFromString (L"{557CF406-1A04-11D3-9A73-0000F81EF32E}", &png);
		ok = image.Save (path, &png, nullptr) == Ok;
	}
	DeleteObject (bitmap);
	DeleteDC (dc);
	ReleaseDC (nullptr, screen);
	GdiplusShutdown (token);
	return ok;
}

__declspec (dllexport) void vh_unload (void* handle)
{
	auto* host = static_cast<Host*> (handle);
	vh_editor_close (handle);
	host->processor->setProcessing (false);
	host->component->setActive (false);
	host->data.unprepare ();
	delete host;
}

} // extern "C"
