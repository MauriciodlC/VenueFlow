import { createRouter, createWebHistory } from 'vue-router'
import type { Role } from '@/stores/session'
import { useSessionStore } from '@/stores/session'

declare module 'vue-router' {
  interface RouteMeta {
    title?: string
    /** Roles allowed to open the route. Omitted = public. */
    roles?: Role[]
  }
}

export const router = createRouter({
  history: createWebHistory(),
  routes: [
    {
      path: '/',
      name: 'search',
      component: () => import('@/views/SearchView.vue'),
      meta: { title: 'Find a space' },
    },
    {
      path: '/venues/:id',
      name: 'venue',
      component: () => import('@/views/VenueView.vue'),
      meta: { title: 'Venue' },
    },
    {
      path: '/bookings/review/:holdId',
      name: 'booking-review',
      component: () => import('@/views/BookingReviewView.vue'),
      meta: { title: 'Review booking', roles: ['guest'] },
    },
    {
      path: '/bookings/:bookingId',
      name: 'booking',
      component: () => import('@/views/BookingConfirmationView.vue'),
      meta: { title: 'Booking', roles: ['guest'] },
    },
    {
      path: '/me/bookings',
      name: 'my-bookings',
      component: () => import('@/views/MyBookingsView.vue'),
      meta: { title: 'My bookings', roles: ['guest'] },
    },
    {
      path: '/me/waitlist',
      name: 'my-waitlist',
      component: () => import('@/views/MyWaitlistView.vue'),
      meta: { title: 'My waitlist', roles: ['guest'] },
    },
    {
      path: '/host',
      name: 'host',
      component: () => import('@/views/HostWorkspaceView.vue'),
      meta: { title: 'Host workspace', roles: ['host'] },
    },
    {
      path: '/host/venues/new',
      name: 'host-venue-new',
      component: () => import('@/views/VenueDraftView.vue'),
      meta: { title: 'New venue', roles: ['host'] },
    },
    {
      path: '/host/venues/:id',
      name: 'host-venue-edit',
      component: () => import('@/views/VenueDraftView.vue'),
      meta: { title: 'Edit venue', roles: ['host'] },
    },
    {
      path: '/host/venues/:id/calendar',
      name: 'host-venue-calendar',
      component: () => import('@/views/RoomCalendarView.vue'),
      meta: { title: 'Calendar', roles: ['host'] },
    },
    {
      path: '/host/venues/:id/bookings',
      name: 'host-venue-bookings',
      component: () => import('@/views/HostBookingsView.vue'),
      meta: { title: 'Bookings', roles: ['host'] },
    },
    {
      path: '/admin',
      name: 'admin',
      component: () => import('@/views/AdminView.vue'),
      meta: { title: 'Admin', roles: ['admin'] },
    },
    {
      path: '/sign-in',
      name: 'sign-in',
      component: () => import('@/views/SignInView.vue'),
      meta: { title: 'Sign in' },
    },
    {
      path: '/:pathMatch(.*)*',
      name: 'not-found',
      component: () => import('@/views/NotFoundView.vue'),
      meta: { title: 'Not found' },
    },
  ],
})

router.beforeEach(async (to) => {
  const roles = to.meta.roles
  if (!roles) return true

  const session = useSessionStore()
  await session.restore()
  if (!session.isSignedIn) {
    return { name: 'sign-in', query: { redirect: to.fullPath } }
  }
  return session.hasRole(...roles) ? true : { name: 'search' }
})

router.afterEach((to) => {
  document.title = to.meta.title ? `${to.meta.title} · VenueFlow` : 'VenueFlow'
})
