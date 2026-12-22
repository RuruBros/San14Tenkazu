#pragma once
// One Detours code change at a time in the game process, shared by EnvironmentBridge.dll and SeasonBridge.dll.
//
// Detours suspends the other threads of the game and allocates and frees its own records while they are stopped. The
// bridges use the process heap (/MT), so a stopped thread may own the lock the next allocation waits for, and nothing
// would ever resume it. During a change the changing thread's operator new/delete therefore use a fixed arena.
//
// Each bridge changes code from its own worker thread. Without a common turn the two workers could stop each other in
// the middle of their changes. The turn is a mutex named after this process and is taken before any bridge lock.
//
// Include this in one translation unit of a binary only: it replaces that binary's global operator new and delete.
#include <windows.h>
#include <tlhelp32.h>
#include <atomic>
#include <cstdlib>
#include <cwchar>
#include <new>
#include <new.h>
#include <vector>
#include "detours.h"
namespace hook_transaction {
inline constexpr DWORD TurnMilliseconds=10000;
inline constexpr unsigned Attempts=8;
namespace detail {
inline constexpr size_t ArenaBytes=128*1024,RecordBytes=64,EditRecords=64;
alignas(16) inline BYTE arena[ArenaBytes];
inline size_t arenaUsed=0;
inline std::atomic<DWORD> arenaOwner{0};
inline bool inArena(const void* value) noexcept {return value>=arena&&value<arena+ArenaBytes;}
// Detours checks for null and reports ERROR_NOT_ENOUGH_MEMORY; throwing here would leave the game suspended.
inline void* take(size_t size) noexcept {
    size=(size+15)&~size_t(15);if(size>ArenaBytes-arenaUsed)return nullptr;
    auto* result=arena+arenaUsed;arenaUsed+=size;return result;
}
struct ArenaScope {
    ArenaScope(){arenaUsed=0;arenaOwner=GetCurrentThreadId();}
    ~ArenaScope(){arenaOwner=0;}
    ArenaScope(const ArenaScope&)=delete;ArenaScope& operator=(const ArenaScope&)=delete;
};
struct Threads {
    std::vector<HANDLE> values;
    Threads()=default;Threads(const Threads&)=delete;Threads& operator=(const Threads&)=delete;
    ~Threads(){for(auto thread:values)CloseHandle(thread);}
    LONG collect() {
        auto snapshot=CreateToolhelp32Snapshot(TH32CS_SNAPTHREAD,0);if(snapshot==INVALID_HANDLE_VALUE)return LONG(GetLastError());
        struct Closing {HANDLE value;~Closing(){CloseHandle(value);}} closing{snapshot};
        THREADENTRY32 entry{sizeof(entry)};if(!Thread32First(snapshot,&entry))return LONG(GetLastError());
        do {
            if(entry.th32OwnerProcessID!=GetCurrentProcessId()||entry.th32ThreadID==GetCurrentThreadId())continue;
            auto thread=OpenThread(THREAD_SUSPEND_RESUME|THREAD_GET_CONTEXT|THREAD_SET_CONTEXT|THREAD_QUERY_INFORMATION|SYNCHRONIZE,FALSE,entry.th32ThreadID);
            if(!thread) {
                // The id is already free: that thread ended after the snapshot and cannot run the changed code.
                if(GetLastError()==ERROR_INVALID_PARAMETER)continue;
                return LONG(GetLastError());
            }
            try{values.push_back(thread);}catch(...){CloseHandle(thread);return ERROR_NOT_ENOUGH_MEMORY;}
        } while(Thread32Next(snapshot,&entry));
        return GetLastError()==ERROR_NO_MORE_FILES?NO_ERROR:LONG(GetLastError());
    }
};
template<class Edit> LONG attempt(const Threads& threads,Edit& edit,HANDLE& refused) {
    if((threads.values.size()+EditRecords)*RecordBytes>ArenaBytes)return ERROR_NOT_ENOUGH_MEMORY;
    ArenaScope scope;LONG result=DetourTransactionBegin();if(result)return result;
    // No heap, loader or CRT lock may be needed from here until commit or abort has resumed every thread.
    for(auto thread:threads.values) {
        DWORD exit{};if(GetExitCodeThread(thread,&exit)&&exit!=STILL_ACTIVE)continue;
        result=DetourUpdateThread(thread);if(result){refused=thread;break;}
    }
    if(!result)result=edit();
    if(!result)return DetourTransactionCommit();
    DetourTransactionAbort();return result;
}
}
// The right to change code in this process. A nonzero error means the other bridge kept it for the whole wait.
class Turn {
    HANDLE mutex=nullptr;
public:
    LONG error=NO_ERROR;
    explicit Turn(DWORD milliseconds=TurnMilliseconds) {
        wchar_t name[64]{};swprintf_s(name,L"Local\\San14Tenkazu.HookTransaction.%lu",GetCurrentProcessId());
        mutex=CreateMutexW(nullptr,FALSE,name);if(!mutex){error=LONG(GetLastError());return;}
        const auto waited=WaitForSingleObject(mutex,milliseconds);
        // An abandoned mutex is owned too: only its former thread ended, and each bridge keeps its own Detours state.
        if(waited==WAIT_OBJECT_0||waited==WAIT_ABANDONED)return;
        error=waited==WAIT_TIMEOUT?LONG(WAIT_TIMEOUT):LONG(GetLastError());CloseHandle(mutex);mutex=nullptr;
    }
    ~Turn(){if(mutex){ReleaseMutex(mutex);CloseHandle(mutex);}}
    Turn(const Turn&)=delete;Turn& operator=(const Turn&)=delete;
};
// Suspends the other threads, runs edit (DetourAttach/DetourDetach calls returning their error) and commits, or aborts
// with the code unchanged. The caller holds its own dispatch locks, taken after the turn.
template<class Edit> LONG change(const Turn& turn,Edit&& edit) {
    if(turn.error)return turn.error;
    for(unsigned count=1;;count++) {
        detail::Threads threads;auto result=threads.collect();if(result)return result;
        HANDLE refused=nullptr;result=detail::attempt(threads,edit,refused);
        // A thread that was ending cannot be suspended. Everything is resumed again, so let it end and start over.
        if(!result||!refused||count==Attempts||WaitForSingleObject(refused,250)!=WAIT_OBJECT_0)return result;
    }
}
}
void* operator new(size_t size) {
    if(hook_transaction::detail::arenaOwner==GetCurrentThreadId())return hook_transaction::detail::take(size);
    for(;;) {
        if(auto* result=std::malloc(size?size:1))return result;
        if(!_callnewh(size))throw std::bad_alloc();
    }
}
void operator delete(void* value) noexcept {if(!hook_transaction::detail::inArena(value))std::free(value);}
void operator delete(void* value,size_t) noexcept {operator delete(value);}
